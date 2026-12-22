using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace IdentityServerProject.Services.Clients;

public sealed partial class ClientCreateService
{
    public Task<ClientCreateResult> CloneClientAsync(string sourceClientId, ClientCreateInputModel input,
        CancellationToken cancellationToken = default)
    {
        (string targetId, string targetName) = AuditTargetOf(input);
        return _audit.ExecuteAuditedAsync(
            AuditAction.Create,
            targetId,
            targetName,
            () => CloneClientCoreAsync(sourceClientId, input!, cancellationToken),
            cancellationToken);
    }

    private async Task<ClientCreateResult> CloneClientCoreAsync(string sourceClientId, ClientCreateInputModel input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        Client? sourceClient = await _configurationDbContext.Clients
            .AsNoTracking()
            .AsSplitQuery()
            .Include(c => c.AllowedGrantTypes)
            .Include(c => c.RedirectUris)
            .Include(c => c.PostLogoutRedirectUris)
            .Include(c => c.AllowedCorsOrigins)
            .Include(c => c.AllowedScopes)
            .Include(c => c.Properties)
            .FirstOrDefaultAsync(c => c.ClientId == sourceClientId, cancellationToken);

        if (sourceClient is null)
            return await DenyAsync(AuditReasonCode.NotFound, input.ClientId ?? string.Empty,
                input.ClientName ?? string.Empty, $"Source client '{sourceClientId}' was not found.",
                ClientCreateResult.Failed("Source client not found.", AdminMutationStatus.NotFound), cancellationToken);

        string? clientId = input.ClientId?.Trim();
        string? clientName = input.ClientName?.Trim();
        string? description = input.Description?.Trim();

        bool clientIdIsInUse = await _configurationDbContext.Clients
            .AsNoTracking()
            .AnyAsync(c => c.ClientId == clientId, cancellationToken);

        if (clientIdIsInUse)
            return await DenyClientIdInUseAsync(clientId!, clientName!, cancellationToken);

        Client clonedClient = CopyClientSettings(sourceClient, clientId!, clientName!, description);
        string? plaintextSecret = AddInitialSecretIfRequired(clonedClient, "Initial client secret (cloned)");

        return await ValidateAndSaveAsync(clonedClient, plaintextSecret,
            $"Cloned client '{clientName}' from '{sourceClientId}'", cancellationToken);
    }

    private static Client CopyClientSettings(Client source, string clientId, string clientName, string? description) =>
        new()
        {
            ClientId = clientId,
            ClientName = clientName,
            Description = description,
            Enabled = source.Enabled,
            ProtocolType = source.ProtocolType,
            RequireClientSecret = source.RequireClientSecret,
            RequireConsent = source.RequireConsent,
            AllowRememberConsent = source.AllowRememberConsent,
            AlwaysIncludeUserClaimsInIdToken = source.AlwaysIncludeUserClaimsInIdToken,
            RequirePkce = source.RequirePkce,
            AllowPlainTextPkce = source.AllowPlainTextPkce,
            RequireRequestObject = source.RequireRequestObject,
            AllowAccessTokensViaBrowser = source.AllowAccessTokensViaBrowser,
            FrontChannelLogoutUri = source.FrontChannelLogoutUri,
            FrontChannelLogoutSessionRequired = source.FrontChannelLogoutSessionRequired,
            BackChannelLogoutUri = source.BackChannelLogoutUri,
            BackChannelLogoutSessionRequired = source.BackChannelLogoutSessionRequired,
            AllowOfflineAccess = source.AllowOfflineAccess,
            IdentityTokenLifetime = source.IdentityTokenLifetime,
            AllowedIdentityTokenSigningAlgorithms = source.AllowedIdentityTokenSigningAlgorithms,
            AccessTokenLifetime = source.AccessTokenLifetime,
            AuthorizationCodeLifetime = source.AuthorizationCodeLifetime,
            ConsentLifetime = source.ConsentLifetime,
            AbsoluteRefreshTokenLifetime = source.AbsoluteRefreshTokenLifetime,
            SlidingRefreshTokenLifetime = source.SlidingRefreshTokenLifetime,
            RefreshTokenUsage = source.RefreshTokenUsage,
            UpdateAccessTokenClaimsOnRefresh = source.UpdateAccessTokenClaimsOnRefresh,
            RefreshTokenExpiration = source.RefreshTokenExpiration,
            AccessTokenType = source.AccessTokenType,
            EnableLocalLogin = source.EnableLocalLogin,
            IncludeJwtId = source.IncludeJwtId,
            AlwaysSendClientClaims = source.AlwaysSendClientClaims,
            ClientClaimsPrefix = source.ClientClaimsPrefix,
            PairWiseSubjectSalt = source.PairWiseSubjectSalt,
            UserSsoLifetime = source.UserSsoLifetime,
            UserCodeType = source.UserCodeType,
            DeviceCodeLifetime = source.DeviceCodeLifetime,
            CibaLifetime = source.CibaLifetime,
            PollingInterval = source.PollingInterval,
            CoordinateLifetimeWithUserSession = source.CoordinateLifetimeWithUserSession,

            AllowedGrantTypes = source.AllowedGrantTypes
                .Select(g => new ClientGrantType { GrantType = g.GrantType }).ToList(),
            RedirectUris = source.RedirectUris.Select(u => new ClientRedirectUri { RedirectUri = u.RedirectUri })
                .ToList(),
            PostLogoutRedirectUris = source.PostLogoutRedirectUris.Select(u => new ClientPostLogoutRedirectUri
                { PostLogoutRedirectUri = u.PostLogoutRedirectUri }).ToList(),
            AllowedCorsOrigins = source.AllowedCorsOrigins.Select(c => new ClientCorsOrigin { Origin = c.Origin })
                .ToList(),
            AllowedScopes = source.AllowedScopes.Select(s => new ClientScope { Scope = s.Scope }).ToList(),
            Properties = source.Properties.Select(p => new ClientProperty { Key = p.Key, Value = p.Value })
                .ToList(),
            ClientSecrets = []
        };
}
