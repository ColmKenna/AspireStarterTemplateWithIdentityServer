using System.Net;
using System.Net.Sockets;

namespace IdentityServerProject.Services.Validation;

public static class UriValidationHelper
{
    public static bool IsValidHttpOrHttpsUri(string? uri, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(uri))
            return false;

        string trimmed = uri.Trim();
        if (trimmed.Length > maxLength)
            return false;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed))
            return false;

        return parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps;
    }

    public static bool IsValidBackChannelLogoutUri(
        string? uri,
        int maxLength,
        BackChannelLogoutPolicy? policy = null)
    {
        if (string.IsNullOrWhiteSpace(uri))
            return false;

        string trimmed = uri.Trim();
        if (trimmed.Length > maxLength)
            return false;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed))
            return false;

        BackChannelLogoutPolicy effectivePolicy = policy ?? BackChannelLogoutPolicy.Strict;

        bool validScheme = effectivePolicy.RequireHttps
            ? string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            : string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
              string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);

        if (!validScheme)
            return false;

        if (!string.IsNullOrEmpty(parsed.UserInfo) || HasAuthorityUserInfoMarker(trimmed))
            return false;

        string host = BackChannelLogoutPolicy.NormalizeHost(parsed.DnsSafeHost);
        if (host.Length == 0)
            return false;

        bool isAllowlistedHost = effectivePolicy.IsHostAllowed(host);

        if (IsLocalhostHost(host))
            return effectivePolicy.AllowLoopback || isAllowlistedHost;

        if (IPAddress.TryParse(host, out IPAddress? ipAddress))
            return IsAllowedBackChannelLogoutIpAddress(ipAddress, effectivePolicy, host);

        return true;
    }

    public static bool IsLocalhostHost(string? host)
    {
        string normalized = BackChannelLogoutPolicy.NormalizeHost(host);
        return string.Equals(normalized, "localhost", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAllowedBackChannelLogoutIpAddress(
        IPAddress address,
        BackChannelLogoutPolicy? policy = null,
        string? host = null)
    {
        ArgumentNullException.ThrowIfNull(address);

        BackChannelLogoutPolicy effectivePolicy = policy ?? BackChannelLogoutPolicy.Strict;
        bool isAllowlistedHost = effectivePolicy.IsHostAllowed(host) ||
                                 effectivePolicy.IsHostAllowed(address.ToString());

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily == AddressFamily.InterNetwork)
            return IsAllowedIPv4Address(address, effectivePolicy.AllowLoopback, isAllowlistedHost);

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return IsAllowedIPv6Address(address, effectivePolicy.AllowLoopback, isAllowlistedHost);

        return false;
    }

    private static bool IsAllowedIPv4Address(IPAddress address, bool allowLoopback, bool isAllowlistedHost)
    {
        Span<byte> bytes = stackalloc byte[4];
        if (!address.TryWriteBytes(bytes, out int written) || written != 4)
            return false;

        byte b0 = bytes[0];
        byte b1 = bytes[1];
        byte b2 = bytes[2];

        // Unspecified / "this network" (0.0.0.0/8) - always blocked.
        if (b0 == 0)
            return false;

        // Loopback (127.0.0.0/8).
        if (b0 == 127)
            return allowLoopback || isAllowlistedHost;

        // Link-local (169.254.0.0/16, including cloud metadata 169.254.169.254) - always blocked.
        if (b0 == 169 && b1 == 254)
            return false;

        // Multicast (224.0.0.0/4) and reserved / broadcast (240.0.0.0/4) - always blocked.
        if (b0 >= 224)
            return false;

        // IETF protocol assignments (192.0.0.0/24) - always blocked.
        if (b0 == 192 && b1 == 0 && b2 == 0)
            return false;

        // RFC 1918 private ranges: 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16.
        if (b0 == 10 ||
            (b0 == 172 && b1 >= 16 && b1 <= 31) ||
            (b0 == 192 && b1 == 168))
            return isAllowlistedHost;

        // Carrier-Grade NAT / Shared Address Space (100.64.0.0/10, RFC 6598).
        if (b0 == 100 && b1 >= 64 && b1 <= 127)
            return isAllowlistedHost;

        // Network interconnect benchmarking (198.18.0.0/15).
        if (b0 == 198 && (b1 == 18 || b1 == 19))
            return isAllowlistedHost;

        return true;
    }

    private static bool IsAllowedIPv6Address(IPAddress address, bool allowLoopback, bool isAllowlistedHost)
    {
        // Unspecified (::) - always blocked.
        if (IPAddress.IPv6Any.Equals(address))
            return false;

        // Loopback (::1).
        if (IPAddress.IsLoopback(address))
            return allowLoopback || isAllowlistedHost;

        // Link-local (fe80::/10), multicast (ff00::/8), Teredo (2001:0000::/32) - always blocked.
        if (address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.IsIPv6Teredo)
            return false;

        // Deprecated site-local (fec0::/10).
        if (address.IsIPv6SiteLocal)
            return isAllowlistedHost;

        Span<byte> bytes = stackalloc byte[16];
        if (!address.TryWriteBytes(bytes, out int written) || written != 16)
            return false;

        // Unique-local IPv6 (fc00::/7).
        if ((bytes[0] & 0xFE) == 0xFC)
            return isAllowlistedHost;

        // Deprecated IPv4-compatible IPv6 (::a.b.c.d, ::/96).
        if (IsZeroSpan(bytes[..12]))
            return IsAllowedIPv4Address(new IPAddress(bytes[12..16]), allowLoopback, isAllowlistedHost);

        // NAT64 well-known prefix (64:ff9b::/96).
        if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xFF && bytes[3] == 0x9B &&
            IsZeroSpan(bytes[4..12]))
            return IsAllowedIPv4Address(new IPAddress(bytes[12..16]), allowLoopback, isAllowlistedHost);

        // 6to4 (2002::/16) embeds an IPv4 address in bytes 2..6.
        if (bytes[0] == 0x20 && bytes[1] == 0x02)
            return IsAllowedIPv4Address(new IPAddress(bytes[2..6]), allowLoopback, isAllowlistedHost);

        return true;
    }

    private static bool IsZeroSpan(ReadOnlySpan<byte> span)
    {
        foreach (byte b in span)
        {
            if (b != 0)
                return false;
        }

        return true;
    }

    private static bool HasAuthorityUserInfoMarker(string uri)
    {
        int schemeSeparator = uri.IndexOf("://", StringComparison.Ordinal);
        if (schemeSeparator < 0)
            return false;

        int authorityStart = schemeSeparator + 3;
        int authorityEnd = uri.IndexOfAny(['/', '?', '#'], authorityStart);
        ReadOnlySpan<char> authority = authorityEnd < 0
            ? uri.AsSpan(authorityStart)
            : uri.AsSpan(authorityStart, authorityEnd - authorityStart);

        return authority.Contains('@');
    }

    public static IEnumerable<string> GetInvalidHttpUris(IEnumerable<string>? uris, int maxLength)
    {
        if (uris is null)
            return Enumerable.Empty<string>();

        return uris
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Where(u => !IsValidHttpOrHttpsUri(u, maxLength));
    }

    public static bool TryNormalizeCorsOrigin(string? origin, int maxLength, out string normalizedOrigin)
    {
        normalizedOrigin = string.Empty;
        if (!IsValidHttpOrHttpsUri(origin, maxLength))
            return false;

        var parsed = new Uri(origin!.Trim(), UriKind.Absolute);
        if (!string.IsNullOrEmpty(parsed.UserInfo)
            || parsed.AbsolutePath != "/"
            || !string.IsNullOrEmpty(parsed.Query)
            || !string.IsNullOrEmpty(parsed.Fragment))
            return false;

        normalizedOrigin = parsed.GetLeftPart(UriPartial.Authority);
        return normalizedOrigin.Length <= maxLength;
    }
}