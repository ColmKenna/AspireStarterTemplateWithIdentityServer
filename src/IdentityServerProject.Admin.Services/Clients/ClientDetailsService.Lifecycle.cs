using System.Globalization;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace IdentityServerProject.Services.Clients;

public sealed partial class ClientDetailsService
{
    public async Task<ClientDetailsModel?> GetClientDetailsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        ClientDetailsRow? client = await LoadClientDetailsRowAsync(clientId.Value, cancellationToken);
        return client is null ? null : MapToClientDetailsModel(client);
    }

    private Task<ClientDetailsRow?> LoadClientDetailsRowAsync(string clientId, CancellationToken cancellationToken) =>
        _configurationDbContext.Clients
            .AsNoTracking()
            .AsSplitQuery()
            .Where(c => c.ClientId == clientId)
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

    private ClientDetailsModel MapToClientDetailsModel(ClientDetailsRow client)
    {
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

    private Task<bool> ToggleClientStatusCoreAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return Task.FromResult(false);

        DateTimeOffset now = _timeProvider.GetUtcNow();
        return ExecuteSerializableClientMutationAsync(
            AuditAction.SetEnabled,
            clientId,
            (setTargetName, ct) => TryToggleClientStatusAsync(clientId, now, setTargetName, ct),
            cancellationToken);
    }

    private async Task<TransactionOutcome<SerializableClientMutation<bool>>> TryToggleClientStatusAsync(
        string clientId,
        DateTimeOffset now,
        Action<string> setTargetName,
        CancellationToken cancellationToken)
    {
        Client? client = await _configurationDbContext.Clients
            .AsSplitQuery()
            .Include(c => c.Properties.Where(p => p.Key == DisabledAtPropertyKey))
            .Include(c => c.AllowedCorsOrigins)
            .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);
        if (client is null)
        {
            setTargetName(clientId);
            return TransactionOutcome.Rollback(SerializableClientMutation<bool>.Deny(
                false, clientId, AuditReasonCode.NotFound, $"Client '{clientId}' was not found."));
        }

        string targetName = client.ClientName ?? clientId;
        setTargetName(targetName);
        List<string> corsOrigins = client.AllowedCorsOrigins.Select(o => o.Origin).ToList();
        client.Enabled = !client.Enabled;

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

        return TransactionOutcome.Commit(SerializableClientMutation<bool>.Commit(
            true, targetName, $"Client status changed to {(client.Enabled ? "Enabled" : "Disabled")}", corsOrigins));
    }

    public Task<ClientDeleteResult>
        DeleteClientAsync(ClientId clientId, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.Delete,
            clientId.Value,
            clientId.Value,
            () => DeleteClientCoreAsync(clientId.Value, cancellationToken),
            cancellationToken);

    private Task<ClientDeleteResult> DeleteClientCoreAsync(string clientId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return _audit.AuditDeniedAsync(
                AuditAction.Delete, AuditReasonCode.NotFound, clientId, clientId,
                ClientNotFoundMessage,
                ClientDeleteResult.Failed(ClientNotFoundMessage, AuditReasonCode.NotFound, AdminMutationStatus.NotFound),
                cancellationToken);

        DateTimeOffset now = _timeProvider.GetUtcNow();
        return ExecuteSerializableClientMutationAsync(
            AuditAction.Delete,
            clientId,
            (setTargetName, ct) => TryDeleteClientAsync(clientId, now, setTargetName, ct),
            cancellationToken);
    }

    private async Task<TransactionOutcome<SerializableClientMutation<ClientDeleteResult>>> TryDeleteClientAsync(
        string clientId,
        DateTimeOffset now,
        Action<string> setTargetName,
        CancellationToken cancellationToken)
    {
        Client? client = await _configurationDbContext.Clients
            .AsSplitQuery()
            .Include(c => c.Properties.Where(p => p.Key == DisabledAtPropertyKey))
            .Include(c => c.AllowedCorsOrigins)
            .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);
        if (client is null)
        {
            setTargetName(clientId);
            return TransactionOutcome.Rollback(SerializableClientMutation<ClientDeleteResult>.Deny(
                ClientDeleteResult.Failed(ClientNotFoundMessage, AuditReasonCode.NotFound, AdminMutationStatus.NotFound),
                clientId, AuditReasonCode.NotFound, ClientNotFoundMessage));
        }

        string clientName = client.ClientName ?? client.ClientId;
        setTargetName(clientName);
        (bool canDelete, string? deleteBlockReason) = EvaluateDeleteEligibility(client, now);
        if (!canDelete)
        {
            AuditReasonCode reasonCode = client.Enabled
                ? AuditReasonCode.ClientEnabled
                : AuditReasonCode.RetentionPeriod;
            return TransactionOutcome.Rollback(SerializableClientMutation<ClientDeleteResult>.Deny(
                ClientDeleteResult.Failed(deleteBlockReason!, reasonCode), clientName, reasonCode, deleteBlockReason!));
        }

        List<string> corsOrigins = client.AllowedCorsOrigins.Select(o => o.Origin).ToList();
        _configurationDbContext.Clients.Remove(client);
        return TransactionOutcome.Commit(SerializableClientMutation<ClientDeleteResult>.Commit(
            ClientDeleteResult.Succeeded(), clientName, $"Deleted client '{clientName}'", corsOrigins));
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

        ValidationErrorDictionary errors = ValidateClientBasicsInput(clientId, trimmedName, trimmedDescription);
        if (errors.HasErrors)
            return await _audit.AuditDeniedAsync(
                AuditAction.UpdateBasics, AuditReasonCode.ValidationFailed, clientId, trimmedName,
                "Client basics validation failed.", AdminMutationResult.ValidationFailure(errors), cancellationToken);

        Client? client = await LoadTrackedClientForScalarUpdateAsync(clientId, cancellationToken);
        if (client is null)
            return await _audit.AuditDeniedAsync(
                AuditAction.UpdateBasics, AuditReasonCode.NotFound, clientId, trimmedName,
                $"Client '{clientId}' was not found.", AdminMutationResult.NotFoundResult(), cancellationToken);

        return await SaveClientBasicsAsync(client, clientId, trimmedName, trimmedDescription, cancellationToken);
    }

    private static ValidationErrorDictionary ValidateClientBasicsInput(
        string clientId, string trimmedName, string? trimmedDescription)
    {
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
        return errors;
    }

    private async Task<AdminMutationResult> SaveClientBasicsAsync(
        Client client, string clientId, string trimmedName, string? trimmedDescription,
        CancellationToken cancellationToken)
    {
        try
        {
            Duende.IdentityServer.Models.Client proposed = client.ToModel();
            proposed.ClientName = trimmedName;
            proposed.Description = trimmedDescription;
            string? validationError = await ValidateClientAsync(proposed, cancellationToken);
            if (validationError is not null)
                return await _audit.AuditDeniedAsync(
                    AuditAction.UpdateBasics, AuditReasonCode.ValidationFailed, clientId, trimmedName,
                    "Client basics validation failed.",
                    AdminMutationResult.ValidationFailure("Input.ClientName", validationError), cancellationToken);

            client.ClientName = trimmedName;
            client.Description = trimmedDescription;
            await _configurationDbContext.SaveChangesAsync(cancellationToken);
            await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);
            await _audit.AuditSucceededAsync(
                AuditAction.UpdateBasics, clientId, trimmedName,
                $"Updated basic settings for client '{trimmedName}'", cancellationToken);
            return AdminMutationResult.Success();
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.UpdateBasics, clientId, trimmedName, ex, cancellationToken);
            throw;
        }
    }
}