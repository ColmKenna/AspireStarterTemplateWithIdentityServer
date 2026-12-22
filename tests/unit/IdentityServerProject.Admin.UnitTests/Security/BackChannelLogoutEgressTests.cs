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
    public async Task Should_BlockConnection_When_ConnectCallbackWithDnsResolvesToDisallowedIp(string resolvedIp)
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
    public async Task Should_BlockConnection_When_ConnectCallbackWithDnsResolvesToMixedPublicAndPrivateIps()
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

    [Theory]
    [InlineData("http://client.example.com/logout")]
    [InlineData("https://user:pass@client.example.com/logout")]
    [InlineData("https://127.0.0.1/logout")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://10.0.0.1/logout")]
    public async Task Should_BlockDisallowedUrisBeforeInnerHandler_When_RequestValidationHandlerWithStrictPolicy(string uri)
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
    public async Task Should_ForwardValidPublicHttpsUri_When_RequestValidationHandlerWithStrictPolicy()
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

    [Fact]
    public async Task Should_BeRejectedBeforeResolution_When_Localhost()
    {
        using var handler = BackChannelLogoutHttpClientHandlerFactory.CreateSocketsHttpHandler(
            BackChannelLogoutPolicy.Strict, (_, _) => throw new InvalidOperationException("Unexpected DNS lookup"));
        using var client = new HttpClient(handler);
        AssertBlockedException(await Assert.ThrowsAnyAsync<Exception>(() => client.GetAsync("https://localhost/logout")));
    }

    [Fact]
    public async Task Should_FailBeforeConnecting_When_EmptyDnsAnswer()
    {
        using var handler = BackChannelLogoutHttpClientHandlerFactory.CreateSocketsHttpHandler(
            BackChannelLogoutPolicy.Strict, (_, _) => ValueTask.FromResult<IPAddress[]>([]));
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://client.test/logout"));
        Assert.Contains("DNS resolution returned no IP addresses", error.ToString());
    }

    [Fact]
    public async Task Should_NotReachInnerHandler_When_MissingUri()
    {
        var inner = new RecordingInnerHandler();
        using var invoker = new HttpMessageInvoker(new BackChannelLogoutRequestValidationHandler(BackChannelLogoutPolicy.Strict)
            { InnerHandler = inner });
        using var request = new HttpRequestMessage();
        await Assert.ThrowsAsync<BackChannelLogoutEgressBlockedException>(() => invoker.SendAsync(request, CancellationToken.None));
        Assert.Equal(0, inner.CallCount);
    }

    [Fact]
    public void Should_ThrowArgumentNullException_When_RequestValidationHandlerPolicyIsNull()
    {
        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() =>
            new BackChannelLogoutRequestValidationHandler(null!));

        Assert.Equal("policy", ex.ParamName);
    }

    [Fact]
    public async Task Should_PropagateWithoutTryingAnotherAddress_When_CancellationDuringResolution()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = BackChannelLogoutHttpClientHandlerFactory.CreateSocketsHttpHandler(
            BackChannelLogoutPolicy.Strict, async (_, token) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return [];
            });
        using var client = new HttpClient(handler);
        var pending = client.GetAsync("https://client.test/logout", cancel.Token);
        await started.Task.WaitAsync(cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task Should_PropagateSocketException_When_AllResolvedAddressesFailToConnect()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int closedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        BackChannelLogoutPolicy devPolicy = BackChannelLogoutPolicy.Create(isDevelopmentOrTesting: true);
        // Both loopback addresses refuse at once. 127.0.0.2 would time out on macOS.
        using SocketsHttpHandler handler = BackChannelLogoutHttpClientHandlerFactory.CreateSocketsHttpHandler(
            devPolicy,
            (_, _) => ValueTask.FromResult<IPAddress[]>([IPAddress.Loopback, IPAddress.IPv6Loopback]));
        using var client = new HttpClient(handler);

        HttpRequestException ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetAsync($"http://unreachable.example:{closedPort}/logout"));

        Assert.IsType<SocketException>(ex.InnerException);
    }

    [Fact]
    public async Task Should_TryNextAddress_When_AddressDoesNotRespond()
    {
        var attempted = new List<IPAddress>();
        using SocketsHttpHandler handler = CreateTwoAddressHandler(async (address, _, token) =>
        {
            attempted.Add(address);
            if (address.Equals(IPAddress.Loopback))
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new SocketException((int)SocketError.ConnectionRefused);
        });
        using var client = new HttpClient(handler);

        HttpRequestException ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetAsync("http://client.example/logout"));

        Assert.IsType<SocketException>(ex.InnerException);
        Assert.Equal([IPAddress.Loopback, IPAddress.IPv6Loopback], attempted);
    }

    [Fact]
    public async Task Should_TimeOutAfterTryingEveryAddress_When_NoAddressResponds()
    {
        var attempted = new List<IPAddress>();
        using SocketsHttpHandler handler = CreateTwoAddressHandler(async (address, _, token) =>
        {
            attempted.Add(address);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("The attempt should have been cancelled.");
        });
        using var client = new HttpClient(handler);

        TaskCanceledException ex = await Assert.ThrowsAsync<TaskCanceledException>(() =>
            client.GetAsync("http://client.example/logout"));

        Assert.IsType<TimeoutException>(ex.InnerException);
        Assert.Equal([IPAddress.Loopback, IPAddress.IPv6Loopback], attempted);
    }

    private static SocketsHttpHandler CreateTwoAddressHandler(
        Func<IPAddress, int, CancellationToken, ValueTask<Stream>> connector) =>
        BackChannelLogoutHttpClientHandlerFactory.CreateSocketsHttpHandler(
            new BackChannelLogoutPolicy(
                requireHttps: false, allowLoopback: true, connectTimeout: TimeSpan.FromSeconds(2)),
            (_, _) => ValueTask.FromResult<IPAddress[]>([IPAddress.Loopback, IPAddress.IPv6Loopback]),
            connector);
}
