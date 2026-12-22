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
///     Input parameters for <see cref="ClientAuthenticationValidator.ValidateAndNormalize" />.
/// </summary>
public sealed record ClientAuthenticationValidationRequest
{
    public IEnumerable<string>? GrantTypes { get; init; }
    public IEnumerable<string>? RedirectUris { get; init; }
    public IEnumerable<string>? PostLogoutRedirectUris { get; init; }
    public IEnumerable<string>? CorsOrigins { get; init; }
    public string FieldPrefix { get; init; } = string.Empty;
    public bool RequireGrantType { get; init; }
    public bool ValidateLogoutUris { get; init; }
    public string? FrontChannelLogoutUri { get; init; }
    public string? BackChannelLogoutUri { get; init; }
    public BackChannelLogoutPolicy? BackChannelLogoutPolicy { get; init; }

    public static ClientAuthenticationValidationRequest ForCreate(
        IEnumerable<string>? grantTypes,
        IEnumerable<string>? redirectUris,
        IEnumerable<string>? postLogoutRedirectUris,
        IEnumerable<string>? corsOrigins) =>
        new()
        {
            GrantTypes = grantTypes,
            RedirectUris = redirectUris,
            PostLogoutRedirectUris = postLogoutRedirectUris,
            CorsOrigins = corsOrigins,
            FieldPrefix = string.Empty,
            RequireGrantType = false,
            ValidateLogoutUris = false
        };

    public static ClientAuthenticationValidationRequest ForUpdate(
        IEnumerable<string>? grantTypes,
        IEnumerable<string>? redirectUris,
        IEnumerable<string>? postLogoutRedirectUris,
        IEnumerable<string>? corsOrigins,
        string? frontChannelLogoutUri = null,
        string? backChannelLogoutUri = null,
        BackChannelLogoutPolicy? backChannelLogoutPolicy = null,
        string fieldPrefix = "Input.") =>
        new()
        {
            GrantTypes = grantTypes,
            RedirectUris = redirectUris,
            PostLogoutRedirectUris = postLogoutRedirectUris,
            CorsOrigins = corsOrigins,
            FieldPrefix = fieldPrefix,
            RequireGrantType = true,
            ValidateLogoutUris = true,
            FrontChannelLogoutUri = frontChannelLogoutUri,
            BackChannelLogoutUri = backChannelLogoutUri,
            BackChannelLogoutPolicy = backChannelLogoutPolicy
        };
}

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

    public static List<string> NormalizeCorsOrigins(IEnumerable<string>? origins, out bool hasInvalidOrigin)
    {
        hasInvalidOrigin = false;
        List<string> normalizedCors = [];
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
        ClientAuthenticationValidationRequest request,
        ValidationErrorDictionary errors)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(errors);

        string prefix = request.FieldPrefix ?? string.Empty;
        List<string> grantTypes = ValidateGrantTypes(request.GrantTypes, request.RequireGrantType, prefix, errors);
        List<string> redirectUris = ValidateUris(
            request.RedirectUris, ValidationConstants.MaxClientRedirectUriLength, $"{prefix}RedirectUris",
            "Each Redirect URI must be an absolute HTTP or HTTPS URL within the configured length limit.", errors);
        List<string> postLogoutUris = ValidateUris(
            request.PostLogoutRedirectUris, ValidationConstants.MaxClientPostLogoutRedirectUriLength,
            $"{prefix}PostLogoutRedirectUris",
            "Each Post-Logout Redirect URI must be an absolute HTTP or HTTPS URL within the configured length limit.",
            errors);
        List<string> corsOrigins = ValidateCorsOrigins(request.CorsOrigins, prefix, errors);
        (string? frontLogoutUri, string? backLogoutUri) = ValidateLogoutUris(request, prefix, errors);

        return new NormalizedClientAuthentication(
            grantTypes, redirectUris, postLogoutUris, corsOrigins, frontLogoutUri, backLogoutUri);
    }

    private static List<string> ValidateGrantTypes(
        IEnumerable<string>? grantTypes,
        bool requireGrantType,
        string prefix,
        ValidationErrorDictionary errors)
    {
        List<string> normalizedGrantTypes = NormalizeDistinctValues(grantTypes);
        if (requireGrantType && normalizedGrantTypes.Count == 0)
            errors.AddError($"{prefix}GrantTypes", "At least one grant type must be selected.");
        else if (normalizedGrantTypes.Any(grantType => grantType.Length > ValidationConstants.MaxGrantTypeLength))
            errors.AddError($"{prefix}GrantTypes",
                $"Grant types cannot exceed {ValidationConstants.MaxGrantTypeLength} characters.");

        return normalizedGrantTypes;
    }

    private static List<string> ValidateUris(
        IEnumerable<string>? uris,
        int maxLength,
        string fieldName,
        string errorMessage,
        ValidationErrorDictionary errors)
    {
        List<string> normalizedUris = NormalizeDistinctValues(uris);
        if (normalizedUris.Any(uri => !UriValidationHelper.IsValidHttpOrHttpsUri(uri, maxLength)))
            errors.AddError(fieldName, errorMessage);

        return normalizedUris;
    }

    private static List<string> ValidateCorsOrigins(
        IEnumerable<string>? corsOrigins,
        string prefix,
        ValidationErrorDictionary errors)
    {
        List<string> normalizedCorsOrigins = NormalizeCorsOrigins(corsOrigins, out bool hasInvalidCorsOrigin);
        if (hasInvalidCorsOrigin)
            errors.AddError($"{prefix}CorsOrigins",
                "Each CORS Origin must contain only an HTTP or HTTPS scheme, host, and optional port.");

        return normalizedCorsOrigins;
    }

    private static (string? FrontChannelLogoutUri, string? BackChannelLogoutUri) ValidateLogoutUris(
        ClientAuthenticationValidationRequest request,
        string prefix,
        ValidationErrorDictionary errors)
    {
        string? normalizedFrontChannelLogoutUri = NormalizeOptionalUri(request.FrontChannelLogoutUri);
        string? normalizedBackChannelLogoutUri = NormalizeOptionalUri(request.BackChannelLogoutUri);

        if (!request.ValidateLogoutUris)
            return (normalizedFrontChannelLogoutUri, normalizedBackChannelLogoutUri);

        if (normalizedFrontChannelLogoutUri is not null &&
            !UriValidationHelper.IsValidHttpOrHttpsUri(normalizedFrontChannelLogoutUri,
                ValidationConstants.MaxLogoutUriLength))
            errors.AddError($"{prefix}FrontChannelLogoutUri",
                "Front-channel logout URI must be an absolute HTTP or HTTPS URL within the configured length limit.");

        BackChannelLogoutPolicy effectiveLogoutPolicy =
            request.BackChannelLogoutPolicy ?? BackChannelLogoutPolicy.Strict;
        if (normalizedBackChannelLogoutUri is not null &&
            !UriValidationHelper.IsValidBackChannelLogoutUri(normalizedBackChannelLogoutUri,
                ValidationConstants.MaxLogoutUriLength,
                effectiveLogoutPolicy))
            errors.AddError($"{prefix}BackChannelLogoutUri",
                effectiveLogoutPolicy.RequireHttps
                    ? "Back-channel logout URI must be an absolute HTTPS URL targeting an allowed public host within the configured length limit."
                    : "Back-channel logout URI must be an absolute HTTP or HTTPS URL targeting an allowed host within the configured length limit.");

        return (normalizedFrontChannelLogoutUri, normalizedBackChannelLogoutUri);
    }
}
