using System.Net;
using System.Net.Sockets;
using System.Text;
using IdentityServerProject.Security;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Admin.IntegrationTests.Security;

public class BackChannelSocketTests
{
    [Fact]
    public async Task Should_ConnectDirectlyToResolvedIp_When_ConnectCallbackWithLoopbackAllowedInDevelopment()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task<string> serverTask = AcceptSingleHttpRequestAsync(
            listener,
            "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK");

        BackChannelLogoutPolicy devPolicy = BackChannelLogoutPolicy.Create(isDevelopmentOrTesting: true);
        // ::1 refuses at once because the listener is IPv4-only. 127.0.0.2 would time out on macOS.
        using SocketsHttpHandler handler = BackChannelLogoutHttpClientHandlerFactory.CreateSocketsHttpHandler(
            devPolicy,
            (_, _) => ValueTask.FromResult<IPAddress[]>([IPAddress.IPv6Loopback, IPAddress.Loopback]));
        using var client = new HttpClient(handler);

        using HttpResponseMessage response = await client.PostAsync(
            $"http://resolved-dev-client.example:{port}/backchannel-logout",
            new StringContent("logout_token=abc"));

        string receivedRequest = await serverTask;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("POST /backchannel-logout HTTP/", receivedRequest, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Should_DeliverLogoutToNextAddress_When_FirstAddressDoesNotRespond()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task<string> serverTask = AcceptSingleHttpRequestAsync(
            listener,
            "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK");

        var policy = new BackChannelLogoutPolicy(
            requireHttps: false, allowLoopback: true, connectTimeout: TimeSpan.FromSeconds(2));
        using SocketsHttpHandler handler = BackChannelLogoutHttpClientHandlerFactory.CreateSocketsHttpHandler(
            policy,
            (_, _) => ValueTask.FromResult<IPAddress[]>([IPAddress.IPv6Loopback, IPAddress.Loopback]),
            async (address, connectPort, token) =>
            {
                if (address.Equals(IPAddress.IPv6Loopback))
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);

                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(address, connectPort, token);
                return new NetworkStream(socket, ownsSocket: true);
            });
        using var client = new HttpClient(handler);

        using HttpResponseMessage response = await client.PostAsync(
            $"http://client.example:{port}/backchannel-logout",
            new StringContent("logout_token=abc"));

        string receivedRequest = await serverTask;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("POST /backchannel-logout HTTP/", receivedRequest, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Should_NotBeFollowed_When_SocketsHttpHandlerWithRedirectResponse()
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

    private static async Task<string> AcceptSingleHttpRequestAsync(TcpListener listener, string rawResponse)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using TcpClient client = await listener.AcceptTcpClientAsync(timeout.Token);
        await using NetworkStream stream = client.GetStream();

        byte[] buffer = new byte[4096];
        int bytesRead = await stream.ReadAsync(buffer, timeout.Token);
        string requestText = Encoding.ASCII.GetString(buffer, 0, bytesRead);

        byte[] responseBytes = Encoding.ASCII.GetBytes(rawResponse);
        await stream.WriteAsync(responseBytes, timeout.Token);
        await stream.FlushAsync(timeout.Token);

        return requestText;
    }
}
