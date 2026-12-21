using System.Data;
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
    public async Task<ClientAuthenticationModel?> GetClientAuthenticationAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        Client? client = await _configurationDbContext.Clients
            .AsNoTracking()
            .AsSplitQuery()
            .Include(c => c.AllowedGrantTypes)
            .Include(c => c.RedirectUris)
            .Include(c => c.PostLogoutRedirectUris)
            .Include(c => c.AllowedCorsOrigins)
            .Include(c => c.Properties)
            .FirstOrDefaultAsync(c => c.ClientId == clientId.Value, cancellationToken);

        if (client is null)
            return null;

        var grantTypes = client.AllowedGrantTypes.Select(g => g.GrantType).OrderBy(g => g, StringComparer.Ordinal)
            .ToList();
        (bool hasDrifted, string? driftDetails) = EvaluatePresetDrift(client, grantTypes);

        return new ClientAuthenticationModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            RequirePkce = client.RequirePkce,
            RequireClientSecret = client.RequireClientSecret,
            GrantTypes = grantTypes,
            RedirectUris = client.RedirectUris.OrderBy(u => u.Id).Select(u => u.RedirectUri).ToList(),
            PostLogoutRedirectUris = client.PostLogoutRedirectUris.OrderBy(u => u.Id)
                .Select(u => u.PostLogoutRedirectUri).ToList(),
            AllowedCorsOrigins = client.AllowedCorsOrigins.OrderBy(o => o.Id).Select(o => o.Origin).ToList(),
            FrontChannelLogoutUri = client.FrontChannelLogoutUri,
            FrontChannelLogoutSessionRequired = client.FrontChannelLogoutSessionRequired,
            BackChannelLogoutUri = client.BackChannelLogoutUri,
            BackChannelLogoutSessionRequired = client.BackChannelLogoutSessionRequired,
            HasDrifted = hasDrifted,
            DriftDetails = driftDetails
        };
    }

    public Task<AdminMutationResult> UpdateClientAuthenticationAsync(ClientId clientId,
        ClientAuthenticationInputModel input, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.UpdateAuthentication,
            clientId.Value,
            clientId.Value,
            () => UpdateClientAuthenticationCoreAsync(clientId.Value, input, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> UpdateClientAuthenticationCoreAsync(string clientId,
        ClientAuthenticationInputModel input, CancellationToken cancellationToken = default)
    {
        clientId = clientId?.Trim() ?? string.Empty;
        var errors = new ValidationErrorDictionary();
        if (clientId.Length == 0) errors.AddError("Id", "Client ID is required.");

        if (input is null)
        {
            errors.AddError("Input", "Authentication settings are required.");
            input = new ClientAuthenticationInputModel();
        }

        NormalizedClientAuthentication normalizedAuth = ClientAuthenticationValidator.ValidateAndNormalize(
            input.GrantTypes,
            input.RedirectUris,
            input.PostLogoutRedirectUris,
            input.CorsOrigins,
            errors,
            fieldPrefix: "Input.",
            requireGrantType: true,
            validateLogoutUris: true,
            frontChannelLogoutUri: input.FrontChannelLogoutUri,
            backChannelLogoutUri: input.BackChannelLogoutUri,
            backChannelLogoutPolicy: _backChannelLogoutPolicy);

        List<string> grantTypes = normalizedAuth.GrantTypes;
        List<string> redirectUris = normalizedAuth.RedirectUris;
        List<string> postLogoutUris = normalizedAuth.PostLogoutRedirectUris;
        List<string> corsOrigins = normalizedAuth.CorsOrigins;
        string? frontChannelLogoutUri = normalizedAuth.FrontChannelLogoutUri;
        string? backChannelLogoutUri = normalizedAuth.BackChannelLogoutUri;

        if (errors.HasErrors)
            return await DenyAuthenticationValidationFailureAsync(clientId, errors, cancellationToken);

        var outcome = AdminMutationResult.NotFoundResult();
        string targetName = clientId;
        List<string> previousCorsOrigins = [];
        try
        {
            IExecutionStrategy strategy = _configurationDbContext.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                _configurationDbContext.ChangeTracker.Clear();
                previousCorsOrigins = [];
                await using IDbContextTransaction transaction =
                    await _configurationDbContext.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable, cancellationToken);
                Client? client = await LoadTrackedClientForAuthenticationUpdateAsync(clientId, cancellationToken);
                if (client is null)
                {
                    outcome = AdminMutationResult.NotFoundResult();
                    await transaction.RollbackAsync(cancellationToken);
                    return;
                }

                targetName = client.ClientName ?? clientId;
                Duende.IdentityServer.Models.Client proposed = client.ToModel();
                proposed.RequirePkce = input.RequirePkce;
                proposed.RequireClientSecret = input.RequireClientSecret;
                proposed.AllowedGrantTypes = grantTypes;
                proposed.RedirectUris = redirectUris;
                proposed.PostLogoutRedirectUris = postLogoutUris;
                proposed.AllowedCorsOrigins = corsOrigins;
                proposed.FrontChannelLogoutUri = frontChannelLogoutUri;
                proposed.FrontChannelLogoutSessionRequired = input.FrontChannelLogoutSessionRequired;
                proposed.BackChannelLogoutUri = backChannelLogoutUri;
                proposed.BackChannelLogoutSessionRequired = input.BackChannelLogoutSessionRequired;
                string? validationError = await ValidateClientAsync(proposed, cancellationToken);
                if (validationError is not null)
                {
                    outcome = AdminMutationResult.ValidationFailure("Input.GrantTypes", validationError);
                    await transaction.RollbackAsync(cancellationToken);
                    return;
                }

                previousCorsOrigins = client.AllowedCorsOrigins.Select(o => o.Origin).ToList();

                client.RequirePkce = input.RequirePkce;
                client.RequireClientSecret = input.RequireClientSecret;
                ReplaceCollection(client.AllowedGrantTypes, grantTypes,
                    grantType => new ClientGrantType { GrantType = grantType });
                ReplaceCollection(client.RedirectUris, redirectUris,
                    uri => new ClientRedirectUri { RedirectUri = uri });
                ReplaceCollection(client.PostLogoutRedirectUris, postLogoutUris,
                    uri => new ClientPostLogoutRedirectUri { PostLogoutRedirectUri = uri });
                ReplaceCollection(client.AllowedCorsOrigins, corsOrigins,
                    origin => new ClientCorsOrigin { Origin = origin });
                client.FrontChannelLogoutUri = frontChannelLogoutUri;
                client.FrontChannelLogoutSessionRequired = input.FrontChannelLogoutSessionRequired;
                client.BackChannelLogoutUri = backChannelLogoutUri;
                client.BackChannelLogoutSessionRequired = input.BackChannelLogoutSessionRequired;
                await _configurationDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                outcome = AdminMutationResult.Success();
            });
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.UpdateAuthentication, clientId, clientId, ex, cancellationToken);
            throw;
        }

        if (!outcome.Succeeded)
            return await DenyAuthenticationFailedAsync(clientId, targetName, outcome, cancellationToken);

        await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);
        List<string> affectedCorsOrigins = previousCorsOrigins.Concat(corsOrigins).ToList();
        if (affectedCorsOrigins.Count > 0)
            await _cacheInvalidator.InvalidateCorsOriginsAsync(affectedCorsOrigins, cancellationToken);

        await _auditWriter.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.UpdateAuthentication, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
            clientId, targetName, Details: "Updated authentication settings"), cancellationToken);
        return outcome;
    }

    private async Task<AdminMutationResult> DenyAuthenticationValidationFailureAsync(
        string clientId, ValidationErrorDictionary errors, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.UpdateAuthentication, AuditReasonCode.ValidationFailed, clientId, clientId,
            "Client authentication validation failed.", cancellationToken);
        return AdminMutationResult.ValidationFailure(errors);
    }

    private async Task<AdminMutationResult> DenyAuthenticationFailedAsync(
        string clientId, string targetName, AdminMutationResult outcome, CancellationToken cancellationToken)
    {
        AuditReasonCode reason = outcome.Status == AdminMutationStatus.NotFound
            ? AuditReasonCode.NotFound
            : AuditReasonCode.ValidationFailed;
        await _audit.AuditDeniedAsync(AuditAction.UpdateAuthentication, reason, clientId, targetName,
            outcome.ErrorMessage ?? "Client authentication validation failed.", cancellationToken);
        return outcome;
    }
}