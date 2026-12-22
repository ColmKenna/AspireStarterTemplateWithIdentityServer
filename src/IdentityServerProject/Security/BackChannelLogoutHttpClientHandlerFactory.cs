using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Security;

/// <summary>
///     Creates the egress-filtered <see cref="SocketsHttpHandler" /> used by Duende IdentityServer's
///     back-channel logout HTTP client. Enforces DNS resolution validation, direct IP connection to
///     prevent DNS rebinding, redirect suppression, and short connection timeouts.
/// </summary>
public static class BackChannelLogoutHttpClientHandlerFactory
{
    public static SocketsHttpHandler CreateSocketsHttpHandler(
        BackChannelLogoutPolicy policy,
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver = null,
        Func<IPAddress, int, CancellationToken, ValueTask<Stream>>? connector = null)
    {
        ArgumentNullException.ThrowIfNull(policy);

        Func<string, CancellationToken, ValueTask<IPAddress[]>> resolver =
            dnsResolver ?? ResolveHostAddressesAsync;
        Func<IPAddress, int, CancellationToken, ValueTask<Stream>> connect =
            connector ?? ConnectSocketAsync;

        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectTimeout = policy.ConnectTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = (context, cancellationToken) =>
                ConnectValidatedAsync(context, policy, resolver, connect, cancellationToken)
        };
    }

    private static async ValueTask<Stream> ConnectValidatedAsync(
        SocketsHttpConnectionContext context,
        BackChannelLogoutPolicy policy,
        Func<string, CancellationToken, ValueTask<IPAddress[]>> dnsResolver,
        Func<IPAddress, int, CancellationToken, ValueTask<Stream>> connect,
        CancellationToken cancellationToken)
    {
        long startedAt = Stopwatch.GetTimestamp();
        string host = context.DnsEndPoint.Host;
        int port = context.DnsEndPoint.Port;

        IPAddress[] resolvedAddresses = await ResolveHostAddressesValidatedAsync(
            host, policy, dnsResolver, cancellationToken);
        ValidateResolvedAddresses(resolvedAddresses, policy, host);

        return await ConnectFirstAvailableAddressAsync(
            resolvedAddresses, host, port, policy.ConnectTimeout, startedAt, connect, cancellationToken);
    }

    private static async ValueTask<IPAddress[]> ResolveHostAddressesValidatedAsync(
        string host,
        BackChannelLogoutPolicy policy,
        Func<string, CancellationToken, ValueTask<IPAddress[]>> dnsResolver,
        CancellationToken cancellationToken)
    {
        if (UriValidationHelper.IsLocalhostHost(host) &&
            !policy.AllowLoopback &&
            !policy.IsHostAllowed(host))
            throw new BackChannelLogoutEgressBlockedException(
                $"Back-channel logout egress to loopback host '{host}' is blocked by policy.");

        IPAddress[] resolvedAddresses = IPAddress.TryParse(host, out IPAddress? literalAddress)
            ? [literalAddress]
            : await dnsResolver(host, cancellationToken);

        if (resolvedAddresses.Length == 0)
            throw new HttpRequestException(
                $"DNS resolution returned no IP addresses for back-channel logout host '{host}'.");

        return resolvedAddresses;
    }

    private static void ValidateResolvedAddresses(
        IPAddress[] resolvedAddresses,
        BackChannelLogoutPolicy policy,
        string host)
    {
        foreach (IPAddress address in resolvedAddresses)
            if (!UriValidationHelper.IsAllowedBackChannelLogoutIpAddress(address, policy, host))
                throw new BackChannelLogoutEgressBlockedException(
                    $"Back-channel logout egress to host '{host}' resolved to blocked address '{address}'.");
    }

    private static async ValueTask<Stream> ConnectFirstAvailableAddressAsync(
        IPAddress[] resolvedAddresses,
        string host,
        int port,
        TimeSpan connectTimeout,
        long startedAt,
        Func<IPAddress, int, CancellationToken, ValueTask<Stream>> connect,
        CancellationToken cancellationToken)
    {
        Exception? lastException = null;
        for (int i = 0; i < resolvedAddresses.Length; i++)
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            // An address that never answers would otherwise use the whole ConnectTimeout, which also
            // covers name resolution, and the rest would never be tried. Share out the time left.
            // The last address needs no limit of its own.
            int addressesLeft = resolvedAddresses.Length - i;
            if (addressesLeft > 1)
            {
                TimeSpan share = (connectTimeout - Stopwatch.GetElapsedTime(startedAt)) / addressesLeft;
                attempt.CancelAfter(share > TimeSpan.Zero ? share : TimeSpan.Zero);
            }

            try
            {
                return await connect(resolvedAddresses[i], port, attempt.Token);
            }
            catch (Exception ex)
            {
                // SocketsHttpHandler only reports a timeout when the exception carries its own token.
                cancellationToken.ThrowIfCancellationRequested();
                lastException = ex;
            }
        }

        if (lastException is not null)
            ExceptionDispatchInfo.Capture(lastException).Throw();

        throw new HttpRequestException($"Unable to connect to back-channel logout host '{host}'.");
    }

    private static async ValueTask<Stream> ConnectSocketAsync(
        IPAddress address,
        int port,
        CancellationToken cancellationToken)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true
        };

        try
        {
            await socket.ConnectAsync(address, port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async ValueTask<IPAddress[]> ResolveHostAddressesAsync(
        string host,
        CancellationToken cancellationToken) =>
        await Dns.GetHostAddressesAsync(host, cancellationToken);
}

/// <summary>
///     Defense-in-depth delegating handler that validates the outbound back-channel logout
///     request URI (scheme, userinfo, length, and host policy) before the request reaches the
///     socket layer, protecting against pre-existing or out-of-band database entries.
/// </summary>
public sealed class BackChannelLogoutRequestValidationHandler : DelegatingHandler
{
    private readonly BackChannelLogoutPolicy _policy;

    public BackChannelLogoutRequestValidationHandler(BackChannelLogoutPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        _policy = policy;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.RequestUri is null ||
            !UriValidationHelper.IsValidBackChannelLogoutUri(
                request.RequestUri.AbsoluteUri,
                ValidationConstants.MaxLogoutUriLength,
                _policy))
        {
            string target = request.RequestUri is null
                ? "<null>"
                : request.RequestUri.GetLeftPart(UriPartial.Authority);

            throw new BackChannelLogoutEgressBlockedException(
                $"Back-channel logout request to '{target}' was blocked by URI validation policy.");
        }

        return base.SendAsync(request, cancellationToken);
    }
}
