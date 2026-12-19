using System.Data;
using System.Globalization;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace IdentityServerProject.Services.Clients;

public sealed partial class ClientDetailsService
{
    public async Task<ClientDetailsModel?> GetClientDetailsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        ClientDetailsRow? client = await _configurationDbContext.Clients
            .AsNoTracking()
            .AsSplitQuery()
            .Where(c => c.ClientId == clientId.Value)
            .Select(c => new ClientDetailsRow
            {
                ClientId = c.ClientId,
                ClientName = c.ClientName,
                Description = c.Description,
                Enabled = c.Enabled,
                RequirePkce = c.RequirePkce,
                RequireClientSecret = c.RequireClientSecret,
                RequireConsent = c.RequireConsent,
                AllowOfflineAccess = c.AllowOfflineAccess,
                AccessTokenLifetime = c.AccessTokenLifetime,
                RedirectUrisCount = c.RedirectUris.Count(),
                CorsOriginsCount = c.AllowedCorsOrigins.Count(),
                SecretsCount = c.ClientSecrets.Count(),
                AllowedScopesCount = c.AllowedScopes.Count(),
                DisabledAtValue = c.Properties
                    .Where(p => p.Key == DisabledAtPropertyKey)
                    .Select(p => p.Value)
                    .FirstOrDefault(),
                AllowedGrantTypes = c.AllowedGrantTypes
                    .OrderBy(g => g.Id)
                    .Select(g => g.GrantType)
                    .ToList(),
                AllowedScopes = c.AllowedScopes
                    .OrderBy(s => s.Id)
                    .Select(s => s.Scope)
                    .ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (client is null)
            return null;

        string grantTypesString = client.AllowedGrantTypes.Count > 0
            ? string.Join(", ", client.AllowedGrantTypes)
            : "None";
        (bool canDelete, string? deleteBlockReason) =
            EvaluateDeleteEligibility(client.Enabled, client.DisabledAtValue, _timeProvider.GetUtcNow());

        return new ClientDetailsModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            Description = client.Description,
            ClientType = DeriveClientType(client.AllowedGrantTypes.FirstOrDefault()),
            Enabled = client.Enabled,
            RequirePkce = client.RequirePkce,
            RequireClientSecret = client.RequireClientSecret,
            RequireConsent = client.RequireConsent,
            AllowOfflineAccess = client.AllowOfflineAccess,
            AccessTokenLifetime = TokenLifetime.FromSeconds(client.AccessTokenLifetime),
            AllowedGrantTypes = grantTypesString,
            RedirectUrisCount = client.RedirectUrisCount,
            CorsOriginsCount = client.CorsOriginsCount,
            SecretsCount = client.SecretsCount,
            AllowedScopesCount = client.AllowedScopesCount,
            AllowedScopes = client.AllowedScopes,
            CanDelete = canDelete,
            DeleteBlockReason = deleteBlockReason
        };
    }

    public async Task<ClientBasicsModel?> GetClientBasicsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        ClientBasicsRow? client = await _configurationDbContext.Clients
            .AsNoTracking()
            .Where(c => c.ClientId == clientId.Value)
            .Select(c => new ClientBasicsRow(c.ClientId, c.ClientName, c.Description))
            .FirstOrDefaultAsync(cancellationToken);

        if (client is null)
            return null;

        return new ClientBasicsModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            Description = client.Description
        };
    }

    private sealed class ClientDetailsRow
    {
        public required string ClientId { get; init; }
        public string? ClientName { get; init; }
        public string? Description { get; init; }
        public bool Enabled { get; init; }
        public bool RequirePkce { get; init; }
        public bool RequireClientSecret { get; init; }
        public bool RequireConsent { get; init; }
        public bool AllowOfflineAccess { get; init; }
        public int AccessTokenLifetime { get; init; }
        public int RedirectUrisCount { get; init; }
        public int CorsOriginsCount { get; init; }
        public int SecretsCount { get; init; }
        public int AllowedScopesCount { get; init; }
        public string? DisabledAtValue { get; init; }
        public List<string> AllowedGrantTypes { get; init; } = [];
        public List<string> AllowedScopes { get; init; } = [];
    }

    private sealed record ClientBasicsRow(string ClientId, string? ClientName, string? Description);

    public Task<bool> ToggleClientStatusAsync(ClientId clientId, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.SetEnabled,
            clientId.Value,
            clientId.Value,
            () => ToggleClientStatusCoreAsync(clientId.Value, cancellationToken),
            cancellationToken);

    private async Task<bool> ToggleClientStatusCoreAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return false;

        string targetName = clientId;
        bool found = false;
        bool enabled = false;
        List<string> corsOrigins = [];
        DateTimeOffset now = _timeProvider.GetUtcNow();
        try
        {
            IExecutionStrategy strategy = _configurationDbContext.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                _configurationDbContext.ChangeTracker.Clear();
                found = false;
                corsOrigins = [];
                await using IDbContextTransaction transaction =
                    await _configurationDbContext.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable, cancellationToken);

                Client? client = await _configurationDbContext.Clients
                    .AsSplitQuery()
                    .Include(c => c.Properties.Where(p => p.Key == DisabledAtPropertyKey))
                    .Include(c => c.AllowedCorsOrigins)
                    .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);
                if (client is null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return;
                }

                found = true;
                targetName = client.ClientName ?? clientId;
                corsOrigins = client.AllowedCorsOrigins.Select(o => o.Origin).ToList();
                client.Enabled = !client.Enabled;
                enabled = client.Enabled;

                ClientProperty? disabledAtProperty =
                    client.Properties.FirstOrDefault(p => p.Key == DisabledAtPropertyKey);
                if (client.Enabled)
                {
                    if (disabledAtProperty is not null) client.Properties.Remove(disabledAtProperty);
                }
                else if (disabledAtProperty is null)
                    client.Properties.Add(new ClientProperty
                    {
                        Key = DisabledAtPropertyKey,
                        Value = now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)
                    });

                await _configurationDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            });

            if (!found)
                return await DenyToggleStatusNotFoundAsync(clientId, cancellationToken);

            await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);
            if (corsOrigins.Count > 0)
                await _cacheInvalidator.InvalidateCorsOriginsAsync(corsOrigins, cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.Client, AuditAction.SetEnabled, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                clientId, targetName,
                Details: $"Client status changed to {(enabled ? "Enabled" : "Disabled")}"), cancellationToken);

            return true;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.SetEnabled, clientId, targetName, ex, cancellationToken);
            throw;
        }
    }

    private async Task<bool> DenyToggleStatusNotFoundAsync(string clientId, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.SetEnabled, AuditReasonCode.NotFound, clientId, clientId,
            $"Client '{clientId}' was not found.", cancellationToken);
        return false;
    }

    public Task<ClientDeleteResult>
        DeleteClientAsync(ClientId clientId, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.Delete,
            clientId.Value,
            clientId.Value,
            () => DeleteClientCoreAsync(clientId.Value, cancellationToken),
            cancellationToken);

    private async Task<ClientDeleteResult> DeleteClientCoreAsync(string clientId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return await DenyDeleteClientNotFoundAsync(clientId, cancellationToken);

        string clientName = clientId;
        List<string> corsOrigins = [];
        var outcome = ClientDeleteResult.Failed(
            ClientNotFoundMessage, AuditReasonCode.NotFound, AdminMutationStatus.NotFound);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        try
        {
            IExecutionStrategy strategy = _configurationDbContext.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                _configurationDbContext.ChangeTracker.Clear();
                corsOrigins = [];
                await using IDbContextTransaction transaction =
                    await _configurationDbContext.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable, cancellationToken);

                Client? client = await _configurationDbContext.Clients
                    .AsSplitQuery()
                    .Include(c => c.Properties.Where(p => p.Key == DisabledAtPropertyKey))
                    .Include(c => c.AllowedCorsOrigins)
                    .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);
                if (client is null)
                {
                    outcome = ClientDeleteResult.Failed(
                        ClientNotFoundMessage, AuditReasonCode.NotFound, AdminMutationStatus.NotFound);
                    await transaction.RollbackAsync(cancellationToken);
                    return;
                }

                clientName = client.ClientName ?? client.ClientId;
                corsOrigins = client.AllowedCorsOrigins.Select(o => o.Origin).ToList();
                (bool canDelete, string? deleteBlockReason) = EvaluateDeleteEligibility(client, now);
                if (!canDelete)
                {
                    AuditReasonCode reasonCode = client.Enabled
                        ? AuditReasonCode.ClientEnabled
                        : AuditReasonCode.RetentionPeriod;
                    outcome = ClientDeleteResult.Failed(deleteBlockReason!, reasonCode);
                    await transaction.RollbackAsync(cancellationToken);
                    return;
                }

                _configurationDbContext.Clients.Remove(client);
                await _configurationDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                outcome = ClientDeleteResult.Succeeded();
            });

            if (!outcome.Success)
                return await DenyDeleteClientFailedAsync(clientId, clientName, outcome, cancellationToken);

            await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);
            if (corsOrigins.Count > 0)
                await _cacheInvalidator.InvalidateCorsOriginsAsync(corsOrigins, cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.Client, AuditAction.Delete, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                clientId, clientName,
                Details: $"Deleted client '{clientName}'"), cancellationToken);

            return outcome;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.Delete, clientId, clientName, ex, cancellationToken);
            throw;
        }
    }

    private async Task<ClientDeleteResult> DenyDeleteClientNotFoundAsync(string clientId, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.Delete, AuditReasonCode.NotFound, clientId, clientId,
            ClientNotFoundMessage, cancellationToken);
        return ClientDeleteResult.Failed(
            ClientNotFoundMessage, AuditReasonCode.NotFound, AdminMutationStatus.NotFound);
    }

    private async Task<ClientDeleteResult> DenyDeleteClientFailedAsync(
        string clientId, string clientName, ClientDeleteResult outcome, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.Delete, AuditReasonCode.From(outcome.ReasonCode), clientId, clientName,
            outcome.ErrorMessage!, cancellationToken);
        return outcome;
    }

    public Task<AdminMutationResult> UpdateClientBasicsAsync(ClientId clientId, string clientName, string? description,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.UpdateBasics,
            clientId.Value,
            clientName ?? clientId.Value,
            () => UpdateClientBasicsCoreAsync(clientId.Value, clientName ?? string.Empty, description,
                cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> UpdateClientBasicsCoreAsync(string clientId, string clientName,
        string? description, CancellationToken cancellationToken = default)
    {
        clientId = clientId?.Trim() ?? string.Empty;

        string trimmedName = clientName?.Trim() ?? string.Empty;
        string? trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        var errors = new ValidationErrorDictionary();
        if (clientId.Length == 0) errors.AddError("Id", "Client ID is required.");
        if (trimmedName.Length == 0)
            errors.AddError("Input.ClientName", "Client Name is required.");
        else if (trimmedName.Length > ValidationConstants.MaxNameLength)
            errors.AddError("Input.ClientName",
                $"Client Name cannot exceed {ValidationConstants.MaxNameLength} characters.");
        if (trimmedDescription is not null && trimmedDescription.Length > ValidationConstants.MaxDescriptionLength)
            errors.AddError("Input.Description",
                $"Description cannot exceed {ValidationConstants.MaxDescriptionLength} characters.");
        if (errors.HasErrors)
            return await DenyBasicsValidationFailureAsync(clientId, trimmedName, errors, cancellationToken);

        Client? client = await LoadTrackedClientForScalarUpdateAsync(clientId, cancellationToken);

        if (client is null)
            return await DenyBasicsClientNotFoundAsync(clientId, trimmedName, cancellationToken);

        try
        {
            Duende.IdentityServer.Models.Client proposed = client.ToModel();
            proposed.ClientName = trimmedName;
            proposed.Description = trimmedDescription;
            string? validationError = await ValidateClientAsync(proposed, cancellationToken);
            if (validationError is not null)
                return await DenyBasicsInvalidConfigurationAsync(clientId, trimmedName, validationError, cancellationToken);

            client.ClientName = trimmedName;
            client.Description = trimmedDescription;

            await _configurationDbContext.SaveChangesAsync(cancellationToken);

            await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.Client, AuditAction.UpdateBasics, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                clientId, trimmedName,
                Details: $"Updated basic settings for client '{trimmedName}'"), cancellationToken);

            return AdminMutationResult.Success();
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.UpdateBasics, clientId, trimmedName, ex, cancellationToken);
            throw;
        }
    }

    private async Task<AdminMutationResult> DenyBasicsValidationFailureAsync(
        string clientId, string trimmedName, ValidationErrorDictionary errors, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.UpdateBasics, AuditReasonCode.ValidationFailed, clientId, trimmedName,
            "Client basics validation failed.", cancellationToken);
        return AdminMutationResult.ValidationFailure(errors);
    }

    private async Task<AdminMutationResult> DenyBasicsClientNotFoundAsync(
        string clientId, string trimmedName, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.UpdateBasics, AuditReasonCode.NotFound, clientId, trimmedName,
            $"Client '{clientId}' was not found.", cancellationToken);
        return AdminMutationResult.NotFoundResult();
    }

    private async Task<AdminMutationResult> DenyBasicsInvalidConfigurationAsync(
        string clientId, string trimmedName, string validationError, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.UpdateBasics, AuditReasonCode.ValidationFailed, clientId, trimmedName,
            "Client basics validation failed.", cancellationToken);
        return AdminMutationResult.ValidationFailure("Input.ClientName", validationError);
    }
}