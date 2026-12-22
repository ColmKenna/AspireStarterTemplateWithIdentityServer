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

    private Task<ClientSecretGenerateResult> GenerateClientSecretCoreAsync(string clientId, string? description,
        DateTime? expiration = null, CancellationToken cancellationToken = default)
    {
        (string? trimmedDescription, AuditReasonCode reasonCode, string? auditDetails,
            ClientSecretGenerateResult? deniedResult) = ValidateGenerateSecretInput(clientId, description, expiration);
        if (deniedResult is not null)
            return _audit.AuditDeniedAsync(
                AuditAction.GenerateSecret, reasonCode, clientId, clientId,
                auditDetails!, deniedResult, cancellationToken);

        return ExecuteSerializableClientMutationAsync(
            AuditAction.GenerateSecret,
            clientId,
            (setTargetName, ct) =>
                TryGenerateClientSecretAsync(clientId, trimmedDescription, expiration, setTargetName, ct),
            cancellationToken);
    }

    private (string? TrimmedDescription, AuditReasonCode ReasonCode, string? AuditDetails,
        ClientSecretGenerateResult? DeniedResult) ValidateGenerateSecretInput(
            string clientId, string? description, DateTime? expiration)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return (null, AuditReasonCode.NotFound, ClientNotFoundMessage,
                ClientSecretGenerateResult.Failed(ClientNotFoundMessage));

        string? trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (trimmedDescription is not null &&
            trimmedDescription.Length > ValidationConstants.MaxClientSecretDescriptionLength)
        {
            string message =
                $"Secret description cannot exceed {ValidationConstants.MaxClientSecretDescriptionLength} characters.";
            return (null, AuditReasonCode.ValidationFailed, message,
                ClientSecretGenerateResult.ValidationFailure("Description", message));
        }

        if (expiration.HasValue && expiration.Value.ToUniversalTime() <= _timeProvider.GetUtcNow().UtcDateTime)
        {
            const string message = "Expiration date must be in the future.";
            return (null, AuditReasonCode.ValidationFailed, message,
                ClientSecretGenerateResult.ValidationFailure("Expiration", message));
        }

        return (trimmedDescription, default, null, null);
    }

    private async Task<TransactionOutcome<SerializableClientMutation<ClientSecretGenerateResult>>>
        TryGenerateClientSecretAsync(
            string clientId,
            string? trimmedDescription,
            DateTime? expiration,
            Action<string> setTargetName,
            CancellationToken cancellationToken)
    {
        Client? client = await _configurationDbContext.Clients
            .Include(c => c.ClientSecrets)
            .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);

        if (client is null)
        {
            setTargetName(clientId);
            return TransactionOutcome.Rollback(SerializableClientMutation<ClientSecretGenerateResult>.Deny(
                ClientSecretGenerateResult.Failed(ClientNotFoundMessage),
                clientId, AuditReasonCode.NotFound, ClientNotFoundMessage));
        }

        string targetName = client.ClientName ?? clientId;
        setTargetName(targetName);
        string plaintextSecret = CryptoRandom.CreateUniqueId();
        client.ClientSecrets.Add(new ClientSecret
        {
            Description = trimmedDescription,
            Value = plaintextSecret.Sha256(),
            Type = SecretType.SharedSecret.ToSecretTypeValue(),
            Expiration = expiration?.ToUniversalTime(),
            Created = _timeProvider.GetUtcNow().UtcDateTime
        });

        return TransactionOutcome.Commit(SerializableClientMutation<ClientSecretGenerateResult>.Commit(
            ClientSecretGenerateResult.Succeeded(plaintextSecret), targetName, "Generated new client secret"));
    }

    public Task<ClientSecretRevokeResult> RevokeClientSecretAsync(ClientId clientId, int secretId,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.RevokeSecret,
            clientId.Value,
            clientId.Value,
            () => RevokeClientSecretCoreAsync(clientId.Value, secretId, cancellationToken),
            cancellationToken);

    private Task<ClientSecretRevokeResult> RevokeClientSecretCoreAsync(string clientId, int secretId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return _audit.AuditDeniedAsync(
                AuditAction.RevokeSecret, AuditReasonCode.NotFound, clientId, clientId,
                ClientNotFoundMessage,
                ClientSecretRevokeResult.Failed(ClientNotFoundMessage, AuditReasonCode.NotFound,
                    AdminMutationStatus.NotFound),
                cancellationToken);

        DateTimeOffset utcNow = _timeProvider.GetUtcNow();
        return ExecuteSerializableClientMutationAsync(
            AuditAction.RevokeSecret,
            clientId,
            (setTargetName, ct) => TryRevokeClientSecretAsync(clientId, secretId, utcNow, setTargetName, ct),
            cancellationToken);
    }

    private async Task<TransactionOutcome<SerializableClientMutation<ClientSecretRevokeResult>>>
        TryRevokeClientSecretAsync(
            string clientId,
            int secretId,
            DateTimeOffset utcNow,
            Action<string> setTargetName,
            CancellationToken cancellationToken)
    {
        Client? client = await _configurationDbContext.Clients
            .Include(c => c.ClientSecrets)
            .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);

        if (client is null)
        {
            setTargetName(clientId);
            return TransactionOutcome.Rollback(SerializableClientMutation<ClientSecretRevokeResult>.Deny(
                ClientSecretRevokeResult.Failed(ClientNotFoundMessage, AuditReasonCode.NotFound,
                    AdminMutationStatus.NotFound),
                clientId, AuditReasonCode.NotFound, ClientNotFoundMessage));
        }

        string targetName = client.ClientName ?? clientId;
        setTargetName(targetName);
        ClientSecret? secret = client.ClientSecrets.FirstOrDefault(s => s.Id == secretId);
        if (secret is null)
            return TransactionOutcome.Rollback(SerializableClientMutation<ClientSecretRevokeResult>.Deny(
                ClientSecretRevokeResult.Failed("Secret not found.", AuditReasonCode.NotFound,
                    AdminMutationStatus.NotFound),
                targetName, AuditReasonCode.NotFound, "Secret not found."));

        bool hasUsableReplacement = client.ClientSecrets.Any(s =>
            s.Id != secretId && (!s.Expiration.HasValue || s.Expiration.Value > utcNow.UtcDateTime));
        if (client.RequireClientSecret && !hasUsableReplacement)
        {
            const string message =
                "This is the last usable secret on a confidential client and cannot be revoked. Generate a usable replacement secret first, or disable the client's secret requirement.";
            return TransactionOutcome.Rollback(SerializableClientMutation<ClientSecretRevokeResult>.Deny(
                ClientSecretRevokeResult.Failed(message, AuditReasonCode.LastUsableSecret),
                targetName, AuditReasonCode.LastUsableSecret, message));
        }

        client.ClientSecrets.Remove(secret);
        return TransactionOutcome.Commit(SerializableClientMutation<ClientSecretRevokeResult>.Commit(
            ClientSecretRevokeResult.Succeeded(), targetName, "Revoked client secret"));
    }
}