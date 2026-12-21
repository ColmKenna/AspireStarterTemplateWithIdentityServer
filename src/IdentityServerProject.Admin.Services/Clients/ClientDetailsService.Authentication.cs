using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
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

    private readonly record struct AuthenticationUpdateAttempt(
        AdminMutationResult Outcome,
        string TargetName,
        List<string> PreviousCorsOrigins);

    private async Task<AdminMutationResult> UpdateClientAuthenticationCoreAsync(string clientId,
        ClientAuthenticationInputModel input, CancellationToken cancellationToken = default)
    {
        clientId = clientId?.Trim() ?? string.Empty;
        (ClientAuthenticationInputModel validatedInput, NormalizedClientAuthentication normalizedAuth,
            ValidationErrorDictionary errors) = ValidateAuthenticationInput(clientId, input);
        if (errors.HasErrors)
            return await _audit.AuditDeniedAsync(
                AuditAction.UpdateAuthentication, AuditReasonCode.ValidationFailed, clientId, clientId,
                "Client authentication validation failed.",
                AdminMutationResult.ValidationFailure(errors),
                cancellationToken);

        AuthenticationUpdateAttempt attempt;
        try
        {
            attempt = await _configurationDbContext.ExecuteSerializableAsync(
                ct => TryUpdateClientAuthenticationAsync(clientId, validatedInput, normalizedAuth, ct),
                cancellationToken);
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.UpdateAuthentication, clientId, clientId, ex, cancellationToken);
            throw;
        }

        if (!attempt.Outcome.Succeeded)
        {
            AuditReasonCode reason = attempt.Outcome.Status == AdminMutationStatus.NotFound
                ? AuditReasonCode.NotFound
                : AuditReasonCode.ValidationFailed;
            return await _audit.AuditDeniedAsync(
                AuditAction.UpdateAuthentication, reason, clientId, attempt.TargetName,
                attempt.Outcome.ErrorMessage ?? "Client authentication validation failed.",
                attempt.Outcome, cancellationToken);
        }

        await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);
        List<string> affectedCorsOrigins = attempt.PreviousCorsOrigins.Concat(normalizedAuth.CorsOrigins).ToList();
        if (affectedCorsOrigins.Count > 0)
            await _cacheInvalidator.InvalidateCorsOriginsAsync(affectedCorsOrigins, cancellationToken);

        await _auditWriter.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.UpdateAuthentication, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
            clientId, attempt.TargetName, Details: "Updated authentication settings"), cancellationToken);
        return attempt.Outcome;
    }

    private (ClientAuthenticationInputModel Input, NormalizedClientAuthentication NormalizedAuth,
        ValidationErrorDictionary Errors) ValidateAuthenticationInput(
            string clientId, ClientAuthenticationInputModel? input)
    {
        var errors = new ValidationErrorDictionary();
        if (clientId.Length == 0)
            errors.AddError("Id", "Client ID is required.");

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

        return (input, normalizedAuth, errors);
    }

    private async Task<TransactionOutcome<AuthenticationUpdateAttempt>> TryUpdateClientAuthenticationAsync(
        string clientId,
        ClientAuthenticationInputModel input,
        NormalizedClientAuthentication normalizedAuth,
        CancellationToken cancellationToken)
    {
        Client? client = await LoadTrackedClientForAuthenticationUpdateAsync(clientId, cancellationToken);
        if (client is null)
            return TransactionOutcome.Rollback(
                new AuthenticationUpdateAttempt(AdminMutationResult.NotFoundResult(), clientId, []));

        string targetName = client.ClientName ?? clientId;
        Duende.IdentityServer.Models.Client proposed = client.ToModel();
        ApplyAuthenticationSettings(proposed, input, normalizedAuth);

        string? validationError = await ValidateClientAsync(proposed, cancellationToken);
        if (validationError is not null)
            return TransactionOutcome.Rollback(new AuthenticationUpdateAttempt(
                AdminMutationResult.ValidationFailure("Input.GrantTypes", validationError), targetName, []));

        List<string> previousCorsOrigins = client.AllowedCorsOrigins.Select(o => o.Origin).ToList();
        ApplyAuthenticationSettings(client, input, normalizedAuth);
        return TransactionOutcome.Commit(
            new AuthenticationUpdateAttempt(AdminMutationResult.Success(), targetName, previousCorsOrigins));
    }

    private static void ApplyAuthenticationSettings(
        Duende.IdentityServer.Models.Client proposed,
        ClientAuthenticationInputModel input,
        NormalizedClientAuthentication normalizedAuth)
    {
        proposed.RequirePkce = input.RequirePkce;
        proposed.RequireClientSecret = input.RequireClientSecret;
        proposed.AllowedGrantTypes = normalizedAuth.GrantTypes;
        proposed.RedirectUris = normalizedAuth.RedirectUris;
        proposed.PostLogoutRedirectUris = normalizedAuth.PostLogoutRedirectUris;
        proposed.AllowedCorsOrigins = normalizedAuth.CorsOrigins;
        proposed.FrontChannelLogoutUri = normalizedAuth.FrontChannelLogoutUri;
        proposed.FrontChannelLogoutSessionRequired = input.FrontChannelLogoutSessionRequired;
        proposed.BackChannelLogoutUri = normalizedAuth.BackChannelLogoutUri;
        proposed.BackChannelLogoutSessionRequired = input.BackChannelLogoutSessionRequired;
    }

    private static void ApplyAuthenticationSettings(
        Client client,
        ClientAuthenticationInputModel input,
        NormalizedClientAuthentication normalizedAuth)
    {
        client.RequirePkce = input.RequirePkce;
        client.RequireClientSecret = input.RequireClientSecret;
        ReplaceCollection(client.AllowedGrantTypes, normalizedAuth.GrantTypes,
            grantType => new ClientGrantType { GrantType = grantType });
        ReplaceCollection(client.RedirectUris, normalizedAuth.RedirectUris,
            uri => new ClientRedirectUri { RedirectUri = uri });
        ReplaceCollection(client.PostLogoutRedirectUris, normalizedAuth.PostLogoutRedirectUris,
            uri => new ClientPostLogoutRedirectUri { PostLogoutRedirectUri = uri });
        ReplaceCollection(client.AllowedCorsOrigins, normalizedAuth.CorsOrigins,
            origin => new ClientCorsOrigin { Origin = origin });
        client.FrontChannelLogoutUri = normalizedAuth.FrontChannelLogoutUri;
        client.FrontChannelLogoutSessionRequired = input.FrontChannelLogoutSessionRequired;
        client.BackChannelLogoutUri = normalizedAuth.BackChannelLogoutUri;
        client.BackChannelLogoutSessionRequired = input.BackChannelLogoutSessionRequired;
    }
}