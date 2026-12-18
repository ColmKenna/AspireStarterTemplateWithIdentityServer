using System.Net;
using System.Net.Sockets;
using System.Text;
using IdentityServerProject.Security;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Admin.UnitTests.Security;

public class BackChannelLogoutEgressTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.10.2")]
    [InlineData("192.168.1.25")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::ffff:10.0.0.1")]
    public async Task ConnectCallback_DnsResolvesToDisallowedIp_BlocksConnection(string resolvedIp)
    {
        IPAddress address = IPAddress.Parse(resolvedIp);
        using SocketsHttpHandler handler = BackChannelLogoutHttpClientHandlerFactory.CreateSocketsHttpHandler(
            BackChannelLogoutPolicy.Strict,
            (_, _) => ValueTask.FromResult<IPAddress[]>([address]));
        using var client = new HttpClient(handler);

        Exception ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            client.PostAsync("https://attacker-controlled.example/logout", new StringContent("logout_token=test")));

        AssertBlockedException(ex);
    }

    [Fact]
    public async Task ConnectCallback_DnsResolvesToMixedPublicAndPrivateIps_BlocksConnection()
    {
        IPAddress[] mixedAddresses =
        [
            IPAddress.Parse("93.184.216.34"),
            IPAddress.Parse("10.0.0.1")
        ];
        using SocketsHttpHandler handler = BackChannelLogoutHttpClientHandlerFactory.CreateSocketsHttpHandler(
            BackChannelLogoutPolicy.Strict,
            (_, _) => ValueTask.FromResult(mixedAddresses));
        using var client = new HttpClient(handler);

        Exception ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            client.PostAsync("https://dual-homed.example/logout", new StringContent("logout_token=test")));

        AssertBlockedException(ex);
    }

    [Fact]
    public async Task ConnectCallback_LoopbackAllowedInDevelopment_ConnectsDirectlyToResolvedIp()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task<string> serverTask = AcceptSingleHttpRequestAsync(
            listener,
            "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK");

        BackChannelLogoutPolicy devPolicy = BackChannelLogoutPolicy.Create(isDevelopmentOrTesting: true);
        using SocketsHttpHandler handler = BackChannelLogoutHttpClientHandlerFactory.CreateSocketsHttpHandler(
            devPolicy,
            (_, _) => ValueTask.FromResult<IPAddress[]>([IPAddress.Loopback]));
        using var client = new HttpClient(handler);

        using HttpResponseMessage response = await client.PostAsync(
            $"http://resolved-dev-client.example:{port}/backchannel-logout",
            new StringContent("logout_token=abc"));

        string receivedRequest = await serverTask;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("POST /backchannel-logout HTTP/", receivedRequest, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SocketsHttpHandler_RedirectResponse_IsNotFollowed()
    {
        using var redirectSource = new TcpListener(IPAddress.Loopback, 0);
        using var redirectTarget = new TcpListener(IPAddress.Loopback, 0);
        redirectSource.Start();
        redirectTarget.Start();

        int sourcePort = ((IPEndPoint)redirectSource.LocalEndpoint).Port;
        int targetPort = ((IPEndPoint)redirectTarget.LocalEndpoint).Port;

        Task<string> sourceTask = AcceptSingleHttpRequestAsync(
            redirectSource,
            $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{targetPort}/internal-secret\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

        int targetHitCount = 0;
        using var targetCts = new CancellationTokenSource();
        Task targetTask = Task.Run(async () =>
        {
            try
            {
                using TcpClient _ = await redirectTarget.AcceptTcpClientAsync(targetCts.Token);
                Interlocked.Increment(ref targetHitCount);
            }
            catch (OperationCanceledException)
            {
            }
            catch (SocketException)
            {
            }
        });

        BackChannelLogoutPolicy devPolicy = BackChannelLogoutPolicy.Create(isDevelopmentOrTesting: true);
        using SocketsHttpHandler handler = BackChannelLogoutHttpClientHandlerFactory.CreateSocketsHttpHandler(devPolicy);
        using var client = new HttpClient(handler);

        using HttpResponseMessage response = await client.PostAsync(
            $"http://127.0.0.1:{sourcePort}/logout",
            new StringContent("logout_token=abc"));

        await sourceTask;
        await targetCts.CancelAsync();
        redirectTarget.Stop();
        await targetTask;

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal(0, targetHitCount);
    }

    [Theory]
    [InlineData("http://client.example.com/logout")]
    [InlineData("https://user:pass@client.example.com/logout")]
    [InlineData("https://127.0.0.1/logout")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://10.0.0.1/logout")]
    public async Task RequestValidationHandler_StrictPolicy_BlocksDisallowedUrisBeforeInnerHandler(string uri)
    {
        var inner = new RecordingInnerHandler();
        using var handler = new BackChannelLogoutRequestValidationHandler(BackChannelLogoutPolicy.Strict)
        {
            InnerHandler = inner
        };
        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<BackChannelLogoutEgressBlockedException>(() =>
            client.PostAsync(uri, new StringContent("logout_token=abc")));

        Assert.Equal(0, inner.CallCount);
    }

    [Fact]
    public async Task RequestValidationHandler_StrictPolicy_ForwardsValidPublicHttpsUri()
    {
        var inner = new RecordingInnerHandler();
        using var handler = new BackChannelLogoutRequestValidationHandler(BackChannelLogoutPolicy.Strict)
        {
            InnerHandler = inner
        };
        using var client = new HttpClient(handler);

        using HttpResponseMessage response = await client.PostAsync(
            "https://client.example.com/backchannel-logout",
            new StringContent("logout_token=abc"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, inner.CallCount);
    }

    private static void AssertBlockedException(Exception ex)
    {
        Exception? current = ex;
        while (current is not null)
        {
            if (current is BackChannelLogoutEgressBlockedException)
                return;
            current = current.InnerException;
        }

        Assert.Fail($"Expected BackChannelLogoutEgressBlockedException in exception chain, but got: {ex}");
    }

    private static async Task<string> AcceptSingleHttpRequestAsync(TcpListener listener, string rawResponse)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        await using NetworkStream stream = client.GetStream();

        byte[] buffer = new byte[4096];
        int bytesRead = await stream.ReadAsync(buffer);
        string requestText = Encoding.ASCII.GetString(buffer, 0, bytesRead);

        byte[] responseBytes = Encoding.ASCII.GetBytes(rawResponse);
        await stream.WriteAsync(responseBytes);
        await stream.FlushAsync();

        return requestText;
    }

    private sealed class RecordingInnerHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
