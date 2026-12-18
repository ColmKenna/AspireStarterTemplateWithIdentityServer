namespace IdentityServerProject.Services.Clients;

/// <summary>
///     Encapsulates the network endpoints, redirect collections, and CORS origins configured for a client.
/// </summary>
public sealed record ClientEndpoints
{
    public ClientEndpoints()
    {
    }

    public ClientEndpoints(
        IEnumerable<string>? redirectUris = null,
        IEnumerable<string>? postLogoutRedirectUris = null,
        IEnumerable<string>? allowedCorsOrigins = null,
        string? frontChannelLogoutUri = null,
        bool frontChannelLogoutSessionRequired = false,
        string? backChannelLogoutUri = null,
        bool backChannelLogoutSessionRequired = false)
    {
        RedirectUris = redirectUris?.ToList() ?? [];
        PostLogoutRedirectUris = postLogoutRedirectUris?.ToList() ?? [];
        AllowedCorsOrigins = allowedCorsOrigins?.ToList() ?? [];
        FrontChannelLogoutUri = frontChannelLogoutUri;
        FrontChannelLogoutSessionRequired = frontChannelLogoutSessionRequired;
        BackChannelLogoutUri = backChannelLogoutUri;
        BackChannelLogoutSessionRequired = backChannelLogoutSessionRequired;
    }

    public List<string> RedirectUris { get; init; } = new();
    public List<string> PostLogoutRedirectUris { get; init; } = new();
    public List<string> AllowedCorsOrigins { get; init; } = new();
    public string? FrontChannelLogoutUri { get; init; }
    public bool FrontChannelLogoutSessionRequired { get; init; }
    public string? BackChannelLogoutUri { get; init; }
    public bool BackChannelLogoutSessionRequired { get; init; }

    /// <summary>
    ///     Normalizes and deduplicates collections in the client endpoints.
    /// </summary>
    public ClientEndpoints Normalize() =>
        this with
        {
            RedirectUris = ClientAuthenticationValidator.NormalizeDistinctValues(RedirectUris),
            PostLogoutRedirectUris = ClientAuthenticationValidator.NormalizeDistinctValues(PostLogoutRedirectUris),
            AllowedCorsOrigins = ClientAuthenticationValidator.NormalizeCorsOrigins(AllowedCorsOrigins),
            FrontChannelLogoutUri = ClientAuthenticationValidator.NormalizeOptionalUri(FrontChannelLogoutUri),
            BackChannelLogoutUri = ClientAuthenticationValidator.NormalizeOptionalUri(BackChannelLogoutUri)
        };
}