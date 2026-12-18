using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Services.Clients;

/// <summary>
///     Normalized client authentication collections and logout URIs returned by <see cref="ClientAuthenticationValidator" />.
/// </summary>
public sealed record NormalizedClientAuthentication(
    List<string> GrantTypes,
    List<string> RedirectUris,
    List<string> PostLogoutRedirectUris,
    List<string> CorsOrigins,
    string? FrontChannelLogoutUri,
    string? BackChannelLogoutUri);

/// <summary>
///     Shared normalization and validation helper for client authentication settings.
/// </summary>
public static class ClientAuthenticationValidator
{
    public static List<string> NormalizeDistinctValues(IEnumerable<string>? values) =>
        (values ?? [])
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Select(value => value.Trim())
        .Distinct(StringComparer.Ordinal)
        .ToList();

    public static string? NormalizeOptionalUri(string? uri) =>
        string.IsNullOrWhiteSpace(uri) ? null : uri.Trim();

    public static List<string> NormalizeCorsOrigins(IEnumerable<string>? origins) =>
        NormalizeCorsOrigins(origins, out _);

    public static List<string> NormalizeCorsOrigins(IEnumerable<string>? origins, out bool hasInvalidOrigin)
    {
        hasInvalidOrigin = false;
        var normalizedCors = new List<string>();
        if (origins is null)
            return normalizedCors;

        foreach (string origin in origins)
        {
            if (string.IsNullOrWhiteSpace(origin))
                continue;

            string trimmed = origin.Trim();
            if (UriValidationHelper.TryNormalizeCorsOrigin(trimmed, ValidationConstants.MaxClientCorsOriginLength,
                    out string normalizedOrigin))
            {
                if (!normalizedCors.Contains(normalizedOrigin, StringComparer.OrdinalIgnoreCase))
                    normalizedCors.Add(normalizedOrigin);
            }
            else
            {
                hasInvalidOrigin = true;
                if (!normalizedCors.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                    normalizedCors.Add(trimmed);
            }
        }

        return normalizedCors;
    }

    public static NormalizedClientAuthentication ValidateAndNormalize(
        IEnumerable<string>? grantTypes,
        IEnumerable<string>? redirectUris,
        IEnumerable<string>? postLogoutRedirectUris,
        IEnumerable<string>? corsOrigins,
        ValidationErrorDictionary errors,
        string fieldPrefix = "",
        bool requireGrantType = false,
        bool validateLogoutUris = false,
        string? frontChannelLogoutUri = null,
        string? backChannelLogoutUri = null,
        BackChannelLogoutPolicy? backChannelLogoutPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(errors);

        string prefix = fieldPrefix ?? string.Empty;

        List<string> normalizedGrantTypes = NormalizeDistinctValues(grantTypes);
        if (requireGrantType && normalizedGrantTypes.Count == 0)
            errors.AddError($"{prefix}GrantTypes", "At least one grant type must be selected.");
        else if (normalizedGrantTypes.Any(grantType => grantType.Length > ValidationConstants.MaxGrantTypeLength))
            errors.AddError($"{prefix}GrantTypes",
                $"Grant types cannot exceed {ValidationConstants.MaxGrantTypeLength} characters.");

        List<string> normalizedRedirectUris = NormalizeDistinctValues(redirectUris);
        if (normalizedRedirectUris.Any(uri =>
                !UriValidationHelper.IsValidHttpOrHttpsUri(uri, ValidationConstants.MaxClientRedirectUriLength)))
            errors.AddError($"{prefix}RedirectUris",
                "Each Redirect URI must be an absolute HTTP or HTTPS URL within the configured length limit.");

        List<string> normalizedPostLogoutUris = NormalizeDistinctValues(postLogoutRedirectUris);
        if (normalizedPostLogoutUris.Any(uri =>
                !UriValidationHelper.IsValidHttpOrHttpsUri(uri,
                    ValidationConstants.MaxClientPostLogoutRedirectUriLength)))
            errors.AddError($"{prefix}PostLogoutRedirectUris",
                "Each Post-Logout Redirect URI must be an absolute HTTP or HTTPS URL within the configured length limit.");

        List<string> normalizedCorsOrigins = NormalizeCorsOrigins(corsOrigins, out bool hasInvalidCorsOrigin);
        if (hasInvalidCorsOrigin)
            errors.AddError($"{prefix}CorsOrigins",
                "Each CORS Origin must contain only an HTTP or HTTPS scheme, host, and optional port.");

        string? normalizedFrontChannelLogoutUri = NormalizeOptionalUri(frontChannelLogoutUri);
        string? normalizedBackChannelLogoutUri = NormalizeOptionalUri(backChannelLogoutUri);

        if (validateLogoutUris)
        {
            if (normalizedFrontChannelLogoutUri is not null &&
                !UriValidationHelper.IsValidHttpOrHttpsUri(normalizedFrontChannelLogoutUri,
                    ValidationConstants.MaxLogoutUriLength))
                errors.AddError($"{prefix}FrontChannelLogoutUri",
                    "Front-channel logout URI must be an absolute HTTP or HTTPS URL within the configured length limit.");

            BackChannelLogoutPolicy effectiveLogoutPolicy = backChannelLogoutPolicy ?? BackChannelLogoutPolicy.Strict;
            if (normalizedBackChannelLogoutUri is not null &&
                !UriValidationHelper.IsValidBackChannelLogoutUri(normalizedBackChannelLogoutUri,
                    ValidationConstants.MaxLogoutUriLength,
                    effectiveLogoutPolicy))
                errors.AddError($"{prefix}BackChannelLogoutUri",
                    effectiveLogoutPolicy.RequireHttps
                        ? "Back-channel logout URI must be an absolute HTTPS URL targeting an allowed public host within the configured length limit."
                        : "Back-channel logout URI must be an absolute HTTP or HTTPS URL targeting an allowed host within the configured length limit.");
        }

        return new NormalizedClientAuthentication(
            normalizedGrantTypes,
            normalizedRedirectUris,
            normalizedPostLogoutUris,
            normalizedCorsOrigins,
            normalizedFrontChannelLogoutUri,
            normalizedBackChannelLogoutUri);
    }
}
