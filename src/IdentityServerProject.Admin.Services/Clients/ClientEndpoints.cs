namespace IdentityServerProject.Services.Clients;

/// <summary>
///     Encapsulates the network endpoints, redirect collections, and CORS origins configured for a client.
/// </summary>
public sealed record ClientEndpoints
{
    public List<string> RedirectUris { get; init; } = [];
    public List<string> PostLogoutRedirectUris { get; init; } = [];
    public List<string> AllowedCorsOrigins { get; init; } = [];
    public string? FrontChannelLogoutUri { get; init; }
    public bool FrontChannelLogoutSessionRequired { get; init; }
    public string? BackChannelLogoutUri { get; init; }
    public bool BackChannelLogoutSessionRequired { get; init; }
}