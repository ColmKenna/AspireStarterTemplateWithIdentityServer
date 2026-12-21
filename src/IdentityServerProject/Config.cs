using Duende.IdentityServer;
using Duende.IdentityServer.Models;
using IdentityServerProject.Configuration;
using IdentityServerProject.Services.Users;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject;

/// <summary>
///     A development client registration, read from <c>Seed:Clients:{clientId}</c>. The applications
///     that need a client describe it in configuration, so this host never names one.
/// </summary>
public sealed record SeedClientSpec(string ClientId, string ClientName, AbsoluteHttpUri Uri, string Secret)
{
    public const string SectionName = "Seed:Clients";

    public static IReadOnlyList<SeedClientSpec> FromConfiguration(IConfiguration configuration) =>
    [
        .. configuration.GetSection(SectionName).GetChildren().Select(client => new SeedClientSpec(
            client.Key,
            string.IsNullOrWhiteSpace(client["DisplayName"]) ? client.Key : client["DisplayName"]!,
            AbsoluteHttpUri.Create(configuration.Required($"{client.Path}:Uri")),
            configuration.Required($"{client.Path}:Secret")))
    ];
}

/// <summary>
///     Token lifetimes applied to the seeded example clients. Duende's own <see cref="Client" />
///     defaults these exact values (3600/300/300) when a Client sets none of them, so this record
///     changes nothing on its own — it exists so <c>IdentityServer:TokenLifetimes</c> in
///     configuration is a real, exercised knob rather than a value nothing reads.
/// </summary>
public sealed record TokenLifetimes(
    int AccessTokenLifetimeSeconds,
    int IdentityTokenLifetimeSeconds,
    int AuthorizationCodeLifetimeSeconds)
{
    public static TokenLifetimes FromConfiguration(IConfiguration configuration) => new(
        configuration.GetValue(
            "IdentityServer:TokenLifetimes:AccessTokenLifetimeSeconds",
            Default.AccessTokenLifetimeSeconds),
        configuration.GetValue(
            "IdentityServer:TokenLifetimes:IdentityTokenLifetimeSeconds",
            Default.IdentityTokenLifetimeSeconds),
        configuration.GetValue(
            "IdentityServer:TokenLifetimes:AuthorizationCodeLifetimeSeconds",
            Default.AuthorizationCodeLifetimeSeconds));

    public static TokenLifetimes Default { get; } = new(
        AccessTokenLifetimeSeconds: 3600,
        IdentityTokenLifetimeSeconds: 300,
        AuthorizationCodeLifetimeSeconds: 300);
}

public static class Config
{
    public const string ApiScopeName = "api";

    // Owned by the extracted admin-services library (ProtectedAdminRoles) so the host and the
    // library's self-demotion/last-administrator guards can never drift onto different role names.
    public const string SysAdminRole = ProtectedAdminRoles.SysAdmin;

    public static IEnumerable<IdentityResource> IdentityResources =>
    [
        new IdentityResources.OpenId(),
        new IdentityResources.Profile(),
        new IdentityResources.Email(),
        new IdentityResource(
            "roles",
            "Roles",
            ["role"])
    ];

    public static IEnumerable<ApiScope> ApiScopes =>
    [
        new ApiScope(ApiScopeName, "Default API Scope")
    ];

    public static IEnumerable<ApiResource> ApiResources =>
    [
        new ApiResource("api-resource", "Default Protected Resource")
        {
            Scopes = { ApiScopeName },
            UserClaims = { "role" }
        }
    ];

    public static IEnumerable<Client> Clients(IReadOnlyList<SeedClientSpec> clients, TokenLifetimes tokenLifetimes) =>
        clients.Select(spec => new Client
        {
            ClientId = spec.ClientId,
            ClientName = spec.ClientName,
            AllowedGrantTypes = GrantTypes.Code,
            RequirePkce = true,
            ClientSecrets = { new Secret(spec.Secret.Sha256()) },
            RedirectUris = { $"{spec.Uri}/signin-oidc" },
            PostLogoutRedirectUris = { $"{spec.Uri}/signout-callback-oidc" },
            FrontChannelLogoutUri = $"{spec.Uri}/signout-oidc",
            AllowedScopes =
            {
                IdentityServerConstants.StandardScopes.OpenId,
                IdentityServerConstants.StandardScopes.Profile,
                "email",
                "roles",
                ApiScopeName
            },
            AllowOfflineAccess = true,
            RequireConsent = false,
            AccessTokenLifetime = tokenLifetimes.AccessTokenLifetimeSeconds,
            IdentityTokenLifetime = tokenLifetimes.IdentityTokenLifetimeSeconds,
            AuthorizationCodeLifetime = tokenLifetimes.AuthorizationCodeLifetimeSeconds
        });
}