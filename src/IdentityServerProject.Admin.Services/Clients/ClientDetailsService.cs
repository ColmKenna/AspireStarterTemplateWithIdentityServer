using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Validation;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace IdentityServerProject.Services.Clients;

public sealed partial class ClientDetailsService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IClientConfigurationValidator clientConfigurationValidator,
    TimeProvider timeProvider,
    IConfigurationStoreCacheInvalidator cacheInvalidator,
    BackChannelLogoutPolicy? backChannelLogoutPolicy = null)
    : IClientOverviewService,
        IClientAuthenticationService,
        IClientPermissionsService,
        IClientSecretsService,
        IClientTokenSettingsService
{
    private const string GrantTypeAuthorizationCode = "authorization_code";
    private const string GrantTypeClientCredentials = "client_credentials";
    private const string GrantTypeHybrid = "hybrid";
    private const string GrantTypeImplicit = "implicit";
    private const string GrantTypeDeviceCode = "urn:ietf:params:oauth:grant-type:device_code";

    private const string ClientNotFoundMessage = "Client not found.";

    public const string DisabledAtPropertyKey = "admin:disabledAt";
    public const int MinimumDisabledDaysBeforeDelete = 90;
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.Client);
    private readonly IAuditWriter _auditWriter = auditWriter;
    private readonly BackChannelLogoutPolicy _backChannelLogoutPolicy =
        backChannelLogoutPolicy ?? BackChannelLogoutPolicy.Strict;
    private readonly IConfigurationStoreCacheInvalidator _cacheInvalidator = cacheInvalidator;
    private readonly IClientConfigurationValidator _clientConfigurationValidator = clientConfigurationValidator;

    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;
    private readonly TimeProvider _timeProvider = timeProvider;

    private Task<Client?> LoadTrackedClientForAuthenticationUpdateAsync(
        string clientId,
        CancellationToken cancellationToken) =>
        _configurationDbContext.Clients
            .AsSplitQuery()
            .Include(client => client.AllowedGrantTypes)
            .Include(client => client.RedirectUris)
            .Include(client => client.PostLogoutRedirectUris)
            .Include(client => client.AllowedCorsOrigins)
            .Include(client => client.ClientSecrets)
            .FirstOrDefaultAsync(client => client.ClientId == clientId, cancellationToken);

    private Task<Client?> LoadTrackedClientForPermissionsUpdateAsync(
        string clientId,
        CancellationToken cancellationToken) =>
        _configurationDbContext.Clients
            .AsSplitQuery()
            .Include(client => client.AllowedGrantTypes)
            .Include(client => client.RedirectUris)
            .Include(client => client.ClientSecrets)
            .Include(client => client.AllowedScopes)
            .FirstOrDefaultAsync(client => client.ClientId == clientId, cancellationToken);

    private Task<Client?> LoadTrackedClientForScalarUpdateAsync(
        string clientId,
        CancellationToken cancellationToken) =>
        _configurationDbContext.Clients
            .Include(client => client.AllowedGrantTypes)
            .Include(client => client.RedirectUris)
            .Include(client => client.ClientSecrets)
            .AsSingleQuery()
            .FirstOrDefaultAsync(client => client.ClientId == clientId, cancellationToken);

    private async Task<string?> ValidateClientAsync(
        Duende.IdentityServer.Models.Client proposed,
        CancellationToken cancellationToken)
    {
        var validationContext = new ClientConfigurationValidationContext(proposed);
        await _clientConfigurationValidator.ValidateAsync(validationContext, cancellationToken);
        return validationContext.IsValid
            ? null
            : validationContext.ErrorMessage ?? "Invalid client configuration.";
    }

    private static void ReplaceCollection<TValue, TEntity>(
        ICollection<TEntity> target,
        IEnumerable<TValue> values,
        Func<TValue, TEntity> create)
    {
        target.Clear();
        foreach (TValue value in values) target.Add(create(value));
    }
}