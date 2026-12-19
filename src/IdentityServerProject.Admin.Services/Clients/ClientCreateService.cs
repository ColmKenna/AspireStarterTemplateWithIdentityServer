using Duende.IdentityModel;
using Duende.IdentityServer;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Validation;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Secrets;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace IdentityServerProject.Services.Clients;

public sealed partial class ClientCreateService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IClientConfigurationValidator clientConfigurationValidator,
    IConfigurationStoreCacheInvalidator cacheInvalidator,
    TimeProvider timeProvider) : IClientCreateService
{
    public const string PresetPropertyKey = "admin:preset";
    private const int DefaultAccessTokenLifetimeSeconds = 3600;
    private const int DefaultIdentityTokenLifetimeSeconds = 300;

    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.Client);
    private readonly IAuditWriter _auditWriter = auditWriter;
    private readonly IConfigurationStoreCacheInvalidator _cacheInvalidator = cacheInvalidator;
    private readonly IClientConfigurationValidator _clientConfigurationValidator = clientConfigurationValidator;

    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;
    private readonly TimeProvider _timeProvider = timeProvider;

    public async Task<List<string>> GetAvailableScopesAsync(CancellationToken cancellationToken = default)
    {
        List<string> identityScopes = await _configurationDbContext.IdentityResources
            .AsNoTracking()
            .Select(i => i.Name)
            .ToListAsync(cancellationToken);

        List<string> apiScopes = await _configurationDbContext.ApiScopes
            .AsNoTracking()
            .Select(a => a.Name)
            .ToListAsync(cancellationToken);

        var availableScopes = identityScopes
            .Concat(apiScopes)
            .Distinct()
            .OrderBy(s => s)
            .ToList();

        return availableScopes;
    }

    public Task<ClientCreateResult> CreateClientAsync(ClientCreateInputModel input,
        CancellationToken cancellationToken = default)
    {
        (string targetId, string targetName) = AuditTargetOf(input);
        return _audit.ExecuteAuditedAsync(
            AuditAction.Create,
            targetId,
            targetName,
            () => CreateClientCoreAsync(input!, cancellationToken),
            cancellationToken);
    }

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

    private static (string TargetId, string TargetName) AuditTargetOf(ClientCreateInputModel? input)
    {
        string targetId = input?.ClientId?.Trim() ?? string.Empty;
        return (targetId, input?.ClientName?.Trim() ?? targetId);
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
            return await DenySourceClientNotFoundAsync(sourceClientId, input.ClientId, input.ClientName, cancellationToken);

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

    private async Task<ClientCreateResult> CreateClientCoreAsync(ClientCreateInputModel input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var errors = new ValidationErrorDictionary();

        string? clientId = input.ClientId?.Trim();
        string? clientName = input.ClientName?.Trim();
        string? description = input.Description?.Trim();
        AddBasicFieldErrors(errors, clientId, clientName, description);

        NormalizedClientAuthentication normalizedAuth = ClientAuthenticationValidator.ValidateAndNormalize(
            input.GrantTypes,
            input.RedirectUris,
            input.PostLogoutRedirectUris,
            input.CorsOrigins,
            errors,
            fieldPrefix: string.Empty,
            requireGrantType: false,
            validateLogoutUris: false);

        // Validate scopes against the durable resource sets. Never invent fallback scopes:
        // a name absent from both stores must be rejected rather than becoming active later.
        List<string> scopes = input.AllowedScopes?
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList() ?? [];
        await AddScopeErrorsAsync(scopes, errors, cancellationToken);

        if (errors.HasErrors)
            return await DenyClientCreationValidationFailureAsync(clientId, clientName, errors, cancellationToken);

        bool clientIdIsInUse = await _configurationDbContext.Clients
            .AsNoTracking()
            .AnyAsync(c => c.ClientId == clientId, cancellationToken);

        if (clientIdIsInUse)
            return await DenyClientIdInUseAsync(clientId!, clientName!, cancellationToken);

        Client client = CreateClientEntity(input, clientId!, clientName!, description);
        AddGrantTypesAndUris(client, normalizedAuth, input.SelectedPreset);

        if (scopes.Count == 0 && input.SelectedPreset != ClientPresetIds.MachineToMachine)
        {
            HashSet<string> defaultScopes = await FindExistingScopesAsync(
                [IdentityServerConstants.StandardScopes.OpenId, IdentityServerConstants.StandardScopes.Profile],
                cancellationToken);
            if (!defaultScopes.Contains(IdentityServerConstants.StandardScopes.OpenId))
                return await DenyMissingOpenIdAsync(clientId!, clientName!, cancellationToken);

            scopes.Add(IdentityServerConstants.StandardScopes.OpenId);
            if (defaultScopes.Contains(IdentityServerConstants.StandardScopes.Profile))
                scopes.Add(IdentityServerConstants.StandardScopes.Profile);
        }

        foreach (string scope in scopes) client.AllowedScopes.Add(new ClientScope { Scope = scope });

        string? plaintextSecret = AddInitialSecretIfRequired(client, "Initial client secret");

        return await ValidateAndSaveAsync(client, plaintextSecret, $"Created client '{clientName}'", cancellationToken);
    }

    private static void AddBasicFieldErrors(
        ValidationErrorDictionary errors, string? clientId, string? clientName, string? description)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            errors.AddError(nameof(ClientCreateInputModel.ClientId), "Client ID is required.");
        else if (clientId.Length > ValidationConstants.MaxClientIdLength)
            errors.AddError(nameof(ClientCreateInputModel.ClientId),
                $"Client ID cannot exceed {ValidationConstants.MaxClientIdLength} characters.");

        if (string.IsNullOrWhiteSpace(clientName))
            errors.AddError(nameof(ClientCreateInputModel.ClientName), "Client Name is required.");
        else if (clientName.Length > ValidationConstants.MaxNameLength)
            errors.AddError(nameof(ClientCreateInputModel.ClientName),
                $"Client Name cannot exceed {ValidationConstants.MaxNameLength} characters.");

        if (description is not null && description.Length > ValidationConstants.MaxDescriptionLength)
            errors.AddError(nameof(ClientCreateInputModel.Description),
                $"Description cannot exceed {ValidationConstants.MaxDescriptionLength} characters.");
    }

    private async Task AddScopeErrorsAsync(
        List<string> scopes, ValidationErrorDictionary errors, CancellationToken cancellationToken)
    {
        if (scopes.Any(scope => scope.Length > ValidationConstants.MaxScopeNameLength))
        {
            errors.AddError(nameof(ClientCreateInputModel.AllowedScopes),
                $"Scopes cannot exceed {ValidationConstants.MaxScopeNameLength} characters.");
            return;
        }

        if (scopes.Count == 0)
            return;

        HashSet<string> validSystemScopes = await FindExistingScopesAsync(scopes, cancellationToken);
        string? unknownScope = scopes.FirstOrDefault(scope => !validSystemScopes.Contains(scope));
        if (unknownScope is not null)
            errors.AddError(nameof(ClientCreateInputModel.AllowedScopes),
                $"Scope '{unknownScope}' is not a valid API scope or identity resource.");
    }

    private static Client CreateClientEntity(
        ClientCreateInputModel input, string clientId, string clientName, string? description)
    {
        var client = new Client
        {
            ClientId = clientId,
            ClientName = clientName,
            Description = description,
            Enabled = true,
            RequirePkce = input.RequirePkce,
            RequireClientSecret = input.RequireClientSecret,
            AccessTokenLifetime = DefaultAccessTokenLifetimeSeconds,
            IdentityTokenLifetime = DefaultIdentityTokenLifetimeSeconds,
            AllowedGrantTypes = [],
            RedirectUris = [],
            PostLogoutRedirectUris = [],
            AllowedCorsOrigins = [],
            AllowedScopes = [],
            ClientSecrets = [],
            Properties = []
        };

        if (!string.IsNullOrWhiteSpace(input.SelectedPreset))
            client.Properties.Add(new ClientProperty
            {
                Key = PresetPropertyKey,
                Value = input.SelectedPreset
            });

        return client;
    }

    private static void AddGrantTypesAndUris(
        Client client, NormalizedClientAuthentication normalizedAuth, string? selectedPreset)
    {
        List<string> grantTypes = normalizedAuth.GrantTypes.Count > 0
            ? normalizedAuth.GrantTypes
            : [selectedPreset == ClientPresetIds.MachineToMachine ? GrantType.ClientCredentials : GrantType.AuthorizationCode];

        foreach (string grantType in grantTypes)
            client.AllowedGrantTypes.Add(new ClientGrantType { GrantType = grantType });

        foreach (string uri in normalizedAuth.RedirectUris)
            client.RedirectUris.Add(new ClientRedirectUri { RedirectUri = uri });

        foreach (string uri in normalizedAuth.PostLogoutRedirectUris)
            client.PostLogoutRedirectUris.Add(new ClientPostLogoutRedirectUri { PostLogoutRedirectUri = uri });

        foreach (string origin in normalizedAuth.CorsOrigins)
            client.AllowedCorsOrigins.Add(new ClientCorsOrigin { Origin = origin });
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

    /// <summary>
    ///     Adds a freshly generated shared secret when the client requires one and returns its plaintext,
    ///     which is the only time the plaintext is available.
    /// </summary>
    private string? AddInitialSecretIfRequired(Client client, string description)
    {
        if (!client.RequireClientSecret)
            return null;

        string plaintextSecret = CryptoRandom.CreateUniqueId();
        client.ClientSecrets.Add(new ClientSecret
        {
            Description = description,
            Value = plaintextSecret.Sha256(),
            Type = SecretType.SharedSecret.ToSecretTypeValue(),
            Created = _timeProvider.GetUtcNow().UtcDateTime
        });
        return plaintextSecret;
    }

    private async Task<ClientCreateResult> ValidateAndSaveAsync(
        Client client, string? plaintextSecret, string auditDetails, CancellationToken cancellationToken)
    {
        string clientId = client.ClientId;
        string clientName = client.ClientName;

        var validationContext = new ClientConfigurationValidationContext(client.ToModel());
        await _clientConfigurationValidator.ValidateAsync(validationContext, cancellationToken);

        if (!validationContext.IsValid)
            return await DenyInvalidClientConfigurationAsync(clientId, clientName, validationContext.ErrorMessage,
                cancellationToken);

        try
        {
            _configurationDbContext.Clients.Add(client);
            await _configurationDbContext.SaveChangesAsync(cancellationToken);

            await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);
            if (client.AllowedCorsOrigins.Count > 0)
                await _cacheInvalidator.InvalidateCorsOriginsAsync(
                    client.AllowedCorsOrigins.Select(o => o.Origin), cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.Client, AuditAction.Create, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                clientId, clientName,
                Details: auditDetails), cancellationToken);

            return ClientCreateResult.Succeeded(clientId, plaintextSecret);
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            return await DenyClientIdInUseAsync(clientId, clientName, cancellationToken);
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.Create, clientId, clientName, ex, cancellationToken);
            throw;
        }
    }

    private async Task<HashSet<string>> FindExistingScopesAsync(
        IReadOnlyList<string> lookupNames,
        CancellationToken cancellationToken)
    {
        if (lookupNames.Count == 0)
            return [with(StringComparer.Ordinal)];

        HashSet<string> existingScopes =
        [
            with(StringComparer.Ordinal),
            .. await _configurationDbContext.IdentityResources
                .AsNoTracking()
                .Where(i => lookupNames.Contains(i.Name))
                .Select(i => i.Name)
                .ToListAsync(cancellationToken)
        ];

        List<string> remainingScopes = lookupNames
            .Where(scope => !existingScopes.Contains(scope))
            .ToList();

        if (remainingScopes.Count > 0)
        {
            List<string> apiScopes = await _configurationDbContext.ApiScopes
                .AsNoTracking()
                .Where(a => remainingScopes.Contains(a.Name))
                .Select(a => a.Name)
                .ToListAsync(cancellationToken);

            existingScopes.UnionWith(apiScopes);
        }

        return existingScopes;
    }

    private async Task<ClientCreateResult> DenySourceClientNotFoundAsync(
        string sourceClientId, string? clientId, string? clientName, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.NotFound, clientId ?? string.Empty, clientName ?? string.Empty,
            $"Source client '{sourceClientId}' was not found.", cancellationToken);
        return ClientCreateResult.Failed("Source client not found.", AdminMutationStatus.NotFound);
    }

    private async Task<ClientCreateResult> DenyClientIdInUseAsync(string clientId, string clientName, CancellationToken cancellationToken)
    {
        string message = $"A client with ID '{clientId}' already exists.";
        await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.NameCollision, clientId, clientName,
            message, cancellationToken);
        return ClientCreateResult.Failed(nameof(ClientCreateInputModel.ClientId), message, AdminMutationStatus.Conflict);
    }

    private async Task<ClientCreateResult> DenyInvalidClientConfigurationAsync(
        string clientId, string clientName, string? errorMessage, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.ValidationFailed, clientId, clientName,
            errorMessage ?? "Invalid client configuration.", cancellationToken);
        return ClientCreateResult.Failed(errorMessage ?? "Invalid client configuration.");
    }

    private async Task<ClientCreateResult> DenyClientCreationValidationFailureAsync(
        string? clientId, string? clientName, ValidationErrorDictionary errors, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.ValidationFailed, clientId ?? string.Empty, clientName ?? string.Empty,
            "Client creation validation failed.", cancellationToken);
        return ClientCreateResult.Failed(errors);
    }

    private async Task<ClientCreateResult> DenyMissingOpenIdAsync(string clientId, string clientName, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.ValidationFailed, clientId, clientName,
            "Client creation requires the 'openid' identity resource.", cancellationToken);
        return ClientCreateResult.Failed(
            nameof(ClientCreateInputModel.AllowedScopes),
            "The required 'openid' identity resource is not configured.");
    }
}
