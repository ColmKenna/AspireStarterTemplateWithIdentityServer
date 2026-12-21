using Duende.IdentityModel;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.Models;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Secrets;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace IdentityServerProject.Services.Clients;

public sealed partial class ClientDetailsService
{
    public async Task<ClientSecretsModel?> GetClientSecretsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        Client? client = await _configurationDbContext.Clients
            .AsNoTracking()
            .Include(c => c.ClientSecrets)
            .FirstOrDefaultAsync(c => c.ClientId == clientId.Value, cancellationToken);

        if (client is null)
            return null;

        return new ClientSecretsModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            RequireClientSecret = client.RequireClientSecret,
            Secrets = client.ClientSecrets
                .OrderBy(s => s.Id)
                .Select(s => new ClientSecretSummary
                {
                    Id = s.Id,
                    Description = s.Description,
                    Created = s.Created,
                    Expiration = s.Expiration
                })
                .ToList()
        };
    }

    public Task<ClientSecretGenerateResult> GenerateClientSecretAsync(ClientId clientId, string? description,
        DateTime? expiration = null, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.GenerateSecret,
            clientId.Value,
            clientId.Value,
            () => GenerateClientSecretCoreAsync(clientId.Value, description, expiration, cancellationToken),
            cancellationToken);

    private async Task<ClientSecretGenerateResult> GenerateClientSecretCoreAsync(string clientId, string? description,
        DateTime? expiration = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return await DenySecretClientNotFoundAsync(clientId, cancellationToken);

        string? trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (trimmedDescription is not null &&
            trimmedDescription.Length > ValidationConstants.MaxClientSecretDescriptionLength)
            return await DenySecretDescriptionTooLongAsync(clientId, cancellationToken);

        if (expiration.HasValue && expiration.Value.ToUniversalTime() <= _timeProvider.GetUtcNow().UtcDateTime)
            return await DenySecretExpirationInPastAsync(clientId, cancellationToken);

        string targetName = clientId;
        try
        {
            ClientSecretGenerateResult outcome = await _configurationDbContext.ExecuteSerializableAsync(async ct =>
            {
                Client? client = await _configurationDbContext.Clients
                    .Include(c => c.ClientSecrets)
                    .FirstOrDefaultAsync(c => c.ClientId == clientId, ct);

                if (client is null)
                {
                    targetName = clientId;
                    return TransactionOutcome.Rollback(ClientSecretGenerateResult.Failed(ClientNotFoundMessage));
                }

                targetName = client.ClientName ?? clientId;
                string plaintextSecret = CryptoRandom.CreateUniqueId();
                client.ClientSecrets.Add(new ClientSecret
                {
                    Description = trimmedDescription,
                    Value = plaintextSecret.Sha256(),
                    Type = SecretType.SharedSecret.ToSecretTypeValue(),
                    Expiration = expiration?.ToUniversalTime(),
                    Created = _timeProvider.GetUtcNow().UtcDateTime
                });

                return TransactionOutcome.Commit(ClientSecretGenerateResult.Succeeded(plaintextSecret));
            }, cancellationToken);

            if (!outcome.Success)
                return await DenySecretGenerationClientNotFoundAsync(clientId, targetName, cancellationToken);

            await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.Client, AuditAction.GenerateSecret, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                clientId, targetName,
                Details: "Generated new client secret"), cancellationToken);

            return outcome;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.GenerateSecret, clientId, targetName, ex, cancellationToken);
            throw;
        }
    }

    private async Task<ClientSecretGenerateResult> DenySecretClientNotFoundAsync(string clientId, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.GenerateSecret, AuditReasonCode.NotFound, clientId, clientId,
            ClientNotFoundMessage, cancellationToken);
        return ClientSecretGenerateResult.Failed(ClientNotFoundMessage);
    }

    private async Task<ClientSecretGenerateResult> DenySecretDescriptionTooLongAsync(string clientId, CancellationToken cancellationToken)
    {
        string message =
            $"Secret description cannot exceed {ValidationConstants.MaxClientSecretDescriptionLength} characters.";
        await _audit.AuditDeniedAsync(AuditAction.GenerateSecret, AuditReasonCode.ValidationFailed, clientId, clientId,
            message, cancellationToken);
        return ClientSecretGenerateResult.ValidationFailure("Description", message);
    }

    private async Task<ClientSecretGenerateResult> DenySecretExpirationInPastAsync(string clientId, CancellationToken cancellationToken)
    {
        const string message = "Expiration date must be in the future.";
        await _audit.AuditDeniedAsync(AuditAction.GenerateSecret, AuditReasonCode.ValidationFailed, clientId, clientId,
            message, cancellationToken);
        return ClientSecretGenerateResult.ValidationFailure("Expiration", message);
    }

    private async Task<ClientSecretGenerateResult> DenySecretGenerationClientNotFoundAsync(
        string clientId, string targetName, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.GenerateSecret, AuditReasonCode.NotFound, clientId, targetName,
            ClientNotFoundMessage, cancellationToken);
        return ClientSecretGenerateResult.Failed(ClientNotFoundMessage);
    }

    public Task<ClientSecretRevokeResult> RevokeClientSecretAsync(ClientId clientId, int secretId,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.RevokeSecret,
            clientId.Value,
            clientId.Value,
            () => RevokeClientSecretCoreAsync(clientId.Value, secretId, cancellationToken),
            cancellationToken);

    private async Task<ClientSecretRevokeResult> RevokeClientSecretCoreAsync(string clientId, int secretId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return await DenyRevokeSecretClientNotFoundAsync(clientId, cancellationToken);

        string targetName = clientId;
        DateTimeOffset utcNow = _timeProvider.GetUtcNow();
        try
        {
            ClientSecretRevokeResult outcome = await _configurationDbContext.ExecuteSerializableAsync(async ct =>
            {
                Client? client = await _configurationDbContext.Clients
                    .Include(c => c.ClientSecrets)
                    .FirstOrDefaultAsync(c => c.ClientId == clientId, ct);

                if (client is null)
                {
                    targetName = clientId;
                    return TransactionOutcome.Rollback(ClientSecretRevokeResult.Failed(
                        ClientNotFoundMessage, AuditReasonCode.NotFound, AdminMutationStatus.NotFound));
                }

                targetName = client.ClientName ?? clientId;
                ClientSecret? secret = client.ClientSecrets.FirstOrDefault(s => s.Id == secretId);
                if (secret is null)
                    return TransactionOutcome.Rollback(ClientSecretRevokeResult.Failed(
                        "Secret not found.", AuditReasonCode.NotFound, AdminMutationStatus.NotFound));

                bool hasUsableReplacement = client.ClientSecrets.Any(s =>
                    s.Id != secretId && (!s.Expiration.HasValue || s.Expiration.Value > utcNow.UtcDateTime));
                if (client.RequireClientSecret && !hasUsableReplacement)
                    return TransactionOutcome.Rollback(ClientSecretRevokeResult.Failed(
                        "This is the last usable secret on a confidential client and cannot be revoked. Generate a usable replacement secret first, or disable the client's secret requirement.",
                        AuditReasonCode.LastUsableSecret));

                client.ClientSecrets.Remove(secret);
                return TransactionOutcome.Commit(ClientSecretRevokeResult.Succeeded());
            }, cancellationToken);

            if (!outcome.Success)
                return await DenyRevokeSecretFailedAsync(clientId, targetName, outcome, cancellationToken);

            await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.Client, AuditAction.RevokeSecret, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                clientId, targetName,
                Details: "Revoked client secret"), cancellationToken);

            return outcome;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.RevokeSecret, clientId, targetName, ex, cancellationToken);
            throw;
        }
    }

    private async Task<ClientSecretRevokeResult> DenyRevokeSecretClientNotFoundAsync(string clientId, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.RevokeSecret, AuditReasonCode.NotFound, clientId, clientId,
            ClientNotFoundMessage, cancellationToken);
        return ClientSecretRevokeResult.Failed(
            ClientNotFoundMessage, AuditReasonCode.NotFound, AdminMutationStatus.NotFound);
    }

    private async Task<ClientSecretRevokeResult> DenyRevokeSecretFailedAsync(
        string clientId, string targetName, ClientSecretRevokeResult outcome, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.RevokeSecret, AuditReasonCode.From(outcome.ReasonCode), clientId, targetName,
            outcome.ErrorMessage!, cancellationToken);
        return outcome;
    }
}