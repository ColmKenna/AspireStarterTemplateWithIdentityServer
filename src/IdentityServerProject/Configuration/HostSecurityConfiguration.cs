using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Configuration;

/// <summary>
///     Fail-closed validation for <c>AllowedHosts</c> and <c>IdentityServer:IssuerUri</c>.
///     Prevents untrusted <c>Host</c> headers from poisoning OIDC discovery metadata, issued token
///     <c>iss</c> claims, and HTTPS redirect <c>Location</c> headers.
/// </summary>
public static class HostSecurityConfiguration
{
    public const string AllowedHostsKey = "AllowedHosts";
    public const string IssuerUriKey = "IdentityServer:IssuerUri";
    private const int MaxIssuerUriLength = 2048;

    /// <summary>
    ///     Validates that <c>AllowedHosts</c> is configured with at least one explicit host and
    ///     does not contain any wildcard (<c>*</c>) entry.
    /// </summary>
    public static void ValidateAllowedHosts(string? configuredAllowedHosts)
    {
        if (string.IsNullOrWhiteSpace(configuredAllowedHosts))
            throw new InvalidOperationException(
                $"{AllowedHostsKey} is required outside Development and Testing and must list one or more explicit hostnames.");

        string[] entries = configuredAllowedHosts.Split(
            ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (entries.Length == 0 || entries.Any(entry => entry.Contains('*', StringComparison.Ordinal)))
            throw new InvalidOperationException(
                $"{AllowedHostsKey} must contain explicit hostnames without '*' wildcards outside Development and Testing.");
    }

    /// <summary>
    ///     Validates <c>IdentityServer:IssuerUri</c>. Outside Development and Testing
    ///     (<paramref name="requireHttps" /> = <see langword="true" />), a canonical absolute HTTPS
    ///     URI without userinfo, query, or fragment is required. In Development and Testing, an
    ///     unset value returns <see langword="null" /> so local dynamic issuer resolution remains
    ///     available, while any configured value is still validated.
    /// </summary>
    public static string? ValidateIssuerUri(string? configuredIssuerUri, bool requireHttps)
    {
        if (string.IsNullOrWhiteSpace(configuredIssuerUri))
        {
            if (requireHttps)
                throw new InvalidOperationException(
                    $"{IssuerUriKey} is required outside Development and Testing and must be an absolute HTTPS URI.");

            return null;
        }

        if (!AbsoluteHttpUri.TryCreate(configuredIssuerUri, MaxIssuerUriLength, out AbsoluteHttpUri validated, out _))
            throw new InvalidOperationException(
                $"{IssuerUriKey} must be a valid absolute {(requireHttps ? "HTTPS" : "HTTP or HTTPS")} URI.");

        var parsed = new Uri(validated.Value, UriKind.Absolute);

        if (requireHttps && !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"{IssuerUriKey} must use the https scheme outside Development and Testing.");

        if (!string.IsNullOrEmpty(parsed.UserInfo) ||
            !string.IsNullOrEmpty(parsed.Query) ||
            !string.IsNullOrEmpty(parsed.Fragment))
            throw new InvalidOperationException(
                $"{IssuerUriKey} must not contain user info, query parameters, or a fragment.");

        return validated.Value;
    }
}
