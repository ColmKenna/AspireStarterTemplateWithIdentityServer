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
            .Order()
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

    private static (string TargetId, string TargetName) AuditTargetOf(ClientCreateInputModel? input)
    {
        string targetId = input?.ClientId?.Trim() ?? string.Empty;
        return (targetId, input?.ClientName?.Trim() ?? targetId);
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
            ClientAuthenticationValidationRequest.ForCreate(
                input.GrantTypes, input.RedirectUris, input.PostLogoutRedirectUris, input.CorsOrigins), errors);

        List<string> scopes = NormalizeAllowedScopes(input.AllowedScopes);
        await AddScopeErrorsAsync(scopes, errors, cancellationToken);
        if (errors.HasErrors)
            return await DenyAsync(AuditReasonCode.ValidationFailed, clientId ?? string.Empty,
                clientName ?? string.Empty, "Client creation validation failed.", ClientCreateResult.Failed(errors),
                cancellationToken);

        if (await _configurationDbContext.Clients.AsNoTracking().AnyAsync(c => c.ClientId == clientId, cancellationToken))
            return await DenyClientIdInUseAsync(clientId!, clientName!, cancellationToken);

        ClientCreateResult? defaultScopeDenial =
            await TryApplyDefaultScopesAsync(scopes, input.SelectedPreset, clientId!, clientName!, cancellationToken);
        if (defaultScopeDenial is not null)
            return defaultScopeDenial;

        Client client = CreateClientEntity(input, clientId!, clientName!, description);
        AddGrantTypesAndUris(client, normalizedAuth, input.SelectedPreset);
        foreach (string scope in scopes) client.AllowedScopes.Add(new ClientScope { Scope = scope });

        string? plaintextSecret = AddInitialSecretIfRequired(client, "Initial client secret");
        return await ValidateAndSaveAsync(client, plaintextSecret, $"Created client '{clientName}'", cancellationToken);
    }

    private async Task<ClientCreateResult?> TryApplyDefaultScopesAsync(
        List<string> scopes,
        string? selectedPreset,
        string clientId,
        string clientName,
        CancellationToken cancellationToken)
    {
        if (scopes.Count > 0 || selectedPreset == ClientPresetIds.MachineToMachine)
            return null;

        HashSet<string> defaultScopes = await FindExistingScopesAsync(
            [IdentityServerConstants.StandardScopes.OpenId, IdentityServerConstants.StandardScopes.Profile],
            cancellationToken);
        if (!defaultScopes.Contains(IdentityServerConstants.StandardScopes.OpenId))
            return await DenyAsync(AuditReasonCode.ValidationFailed, clientId, clientName,
                "Client creation requires the 'openid' identity resource.",
                ClientCreateResult.Failed(nameof(ClientCreateInputModel.AllowedScopes),
                    "The required 'openid' identity resource is not configured."),
                cancellationToken);

        scopes.Add(IdentityServerConstants.StandardScopes.OpenId);
        if (defaultScopes.Contains(IdentityServerConstants.StandardScopes.Profile))
            scopes.Add(IdentityServerConstants.StandardScopes.Profile);

        return null;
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
        {
            string message = validationContext.ErrorMessage ?? "Invalid client configuration.";
            return await DenyAsync(AuditReasonCode.ValidationFailed, clientId, clientName, message,
                ClientCreateResult.Failed(message), cancellationToken);
        }

        try
        {
            _configurationDbContext.Clients.Add(client);
            await _configurationDbContext.SaveChangesAsync(cancellationToken);

            await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);
            if (client.AllowedCorsOrigins.Count > 0)
                await _cacheInvalidator.InvalidateCorsOriginsAsync(
                    client.AllowedCorsOrigins.Select(o => o.Origin), cancellationToken);

            await _audit.AuditSucceededAsync(
                AuditAction.Create, clientId, clientName, auditDetails, cancellationToken);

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

    private Task<ClientCreateResult> DenyAsync(AuditReasonCode reasonCode, string targetId, string targetName,
        string details, ClientCreateResult result, CancellationToken cancellationToken) =>
        _audit.AuditDeniedAsync(AuditAction.Create, reasonCode, targetId, targetName, details, result, cancellationToken);

    private Task<ClientCreateResult> DenyClientIdInUseAsync(string clientId, string clientName,
        CancellationToken cancellationToken)
    {
        string message = $"A client with ID '{clientId}' already exists.";
        return DenyAsync(AuditReasonCode.NameCollision, clientId, clientName, message,
            ClientCreateResult.Failed(nameof(ClientCreateInputModel.ClientId), message, AdminMutationStatus.Conflict),
            cancellationToken);
    }
}
