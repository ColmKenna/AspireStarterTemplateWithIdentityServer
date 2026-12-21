using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace IdentityServerProject.Services.Clients;

public sealed partial class ClientDetailsService
{
    public async Task<ClientPermissionsModel?> GetClientPermissionsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        Client? client = await _configurationDbContext.Clients
            .AsNoTracking()
            .AsSplitQuery()
            .Include(c => c.AllowedGrantTypes)
            .Include(c => c.AllowedScopes)
            .FirstOrDefaultAsync(c => c.ClientId == clientId.Value, cancellationToken);

        if (client is null)
            return null;

        bool isInteractive = IsInteractiveClient(client);

        List<string> identityScopes = isInteractive
            ? await _configurationDbContext.IdentityResources
                .AsNoTracking()
                .Select(i => i.Name)
                .OrderBy(n => n)
                .ToListAsync(cancellationToken)
            : [];

        List<string> apiScopes = await _configurationDbContext.ApiScopes
            .AsNoTracking()
            .Select(a => a.Name)
            .OrderBy(n => n)
            .ToListAsync(cancellationToken);

        return new ClientPermissionsModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            IsInteractive = isInteractive,
            AllowedScopes = client.AllowedScopes.OrderBy(s => s.Id).Select(s => s.Scope).ToList(),
            AvailableIdentityScopes = identityScopes,
            AvailableApiScopes = apiScopes
        };
    }

    public Task<AdminMutationResult> UpdateClientPermissionsAsync(ClientId clientId, ScopeSet allowedScopes,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.UpdatePermissions,
            clientId.Value,
            clientId.Value,
            () => UpdateClientPermissionsCoreAsync(clientId.Value, allowedScopes ?? ScopeSet.Empty, cancellationToken),
            cancellationToken);

    private readonly record struct PermissionsUpdateAttempt(AdminMutationResult Outcome, string TargetName);

    private async Task<AdminMutationResult> UpdateClientPermissionsCoreAsync(string clientId, ScopeSet allowedScopes,
        CancellationToken cancellationToken = default)
    {
        clientId = clientId?.Trim() ?? string.Empty;
        IReadOnlyList<string> requestedScopes = allowedScopes.ToValues();
        if (ValidatePermissionsInput(clientId, requestedScopes) is { } inputFailure)
            return await _audit.AuditDeniedAsync(
                AuditAction.UpdatePermissions, AuditReasonCode.ValidationFailed, clientId, clientId,
                "Client permissions validation failed.",
                inputFailure,
                cancellationToken);

        PermissionsUpdateAttempt attempt;
        try
        {
            attempt = await _configurationDbContext.ExecuteSerializableAsync(
                ct => TryUpdateClientPermissionsAsync(clientId, requestedScopes, ct),
                cancellationToken);
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.UpdatePermissions, clientId, clientId, ex, cancellationToken);
            throw;
        }

        if (!attempt.Outcome.Succeeded)
        {
            AuditReasonCode reason = attempt.Outcome.Status == AdminMutationStatus.NotFound
                ? AuditReasonCode.NotFound
                : AuditReasonCode.ValidationFailed;
            return await _audit.AuditDeniedAsync(
                AuditAction.UpdatePermissions, reason, clientId, attempt.TargetName,
                attempt.Outcome.ErrorMessage ?? "Client permissions validation failed.",
                attempt.Outcome, cancellationToken);
        }

        await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);

        await _auditWriter.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.UpdatePermissions, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
            clientId, attempt.TargetName, Details: "Updated allowed scopes"), cancellationToken);
        return attempt.Outcome;
    }

    private async Task<TransactionOutcome<PermissionsUpdateAttempt>> TryUpdateClientPermissionsAsync(
        string clientId,
        IReadOnlyList<string> requestedScopes,
        CancellationToken cancellationToken)
    {
        Client? client = await LoadTrackedClientForPermissionsUpdateAsync(clientId, cancellationToken);
        if (client is null)
            return TransactionOutcome.Rollback(
                new PermissionsUpdateAttempt(AdminMutationResult.NotFoundResult(), clientId));

        string targetName = client.ClientName ?? clientId;
        bool isInteractive = IsInteractiveClient(client);
        List<string> identityLookupNames = BuildIdentityLookupNames(requestedScopes, isInteractive);
        HashSet<string> identityScopeSet =
            await LoadExistingIdentityScopeNamesAsync(identityLookupNames, cancellationToken);

        List<string> apiLookupNames = requestedScopes
            .Where(scope => !identityScopeSet.Contains(scope))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        HashSet<string> apiScopeSet = await LoadExistingApiScopeNamesAsync(apiLookupNames, cancellationToken);

        (List<string>? finalScopes, AdminMutationResult? scopeFailure) = ResolveFinalScopes(
            requestedScopes, isInteractive, identityLookupNames, identityScopeSet, apiScopeSet);
        if (scopeFailure is not null)
            return TransactionOutcome.Rollback(new PermissionsUpdateAttempt(scopeFailure, targetName));

        Duende.IdentityServer.Models.Client proposed = client.ToModel();
        proposed.AllowedScopes = finalScopes!;
        string? validationError = await ValidateClientAsync(proposed, cancellationToken);
        if (validationError is not null)
            return TransactionOutcome.Rollback(new PermissionsUpdateAttempt(
                AdminMutationResult.ValidationFailure("Input.AllowedScopes", validationError), targetName));

        ReplaceCollection(client.AllowedScopes, finalScopes!, scope => new ClientScope { Scope = scope });
        return TransactionOutcome.Commit(new PermissionsUpdateAttempt(AdminMutationResult.Success(), targetName));
    }

    private static AdminMutationResult? ValidatePermissionsInput(
        string clientId,
        IReadOnlyList<string> requestedScopes)
    {
        if (clientId.Length == 0)
            return AdminMutationResult.ValidationFailure("Id", "Client ID is required.");

        if (requestedScopes.Any(scope => scope.Length > ValidationConstants.MaxScopeNameLength))
            return AdminMutationResult.ValidationFailure(
                "Input.AllowedScopes",
                $"Scopes cannot exceed {ValidationConstants.MaxScopeNameLength} characters.");

        return null;
    }

    private static List<string> BuildIdentityLookupNames(IReadOnlyList<string> requestedScopes, bool isInteractive) =>
        isInteractive
            ? requestedScopes.Union(["openid"], StringComparer.Ordinal).ToList()
            : requestedScopes.Distinct(StringComparer.Ordinal).ToList();

    private async Task<HashSet<string>> LoadExistingIdentityScopeNamesAsync(
        List<string> names,
        CancellationToken cancellationToken)
    {
        if (names.Count == 0)
            return new HashSet<string>(StringComparer.Ordinal);

        List<string> found = await _configurationDbContext.IdentityResources
            .AsNoTracking()
            .Where(resource => names.Contains(resource.Name))
            .Select(resource => resource.Name)
            .ToListAsync(cancellationToken);
        return new HashSet<string>(found, StringComparer.Ordinal);
    }

    private async Task<HashSet<string>> LoadExistingApiScopeNamesAsync(
        List<string> names,
        CancellationToken cancellationToken)
    {
        if (names.Count == 0)
            return new HashSet<string>(StringComparer.Ordinal);

        List<string> found = await _configurationDbContext.ApiScopes
            .AsNoTracking()
            .Where(scope => names.Contains(scope.Name))
            .Select(scope => scope.Name)
            .ToListAsync(cancellationToken);
        return new HashSet<string>(found, StringComparer.Ordinal);
    }

    private static (List<string>? FinalScopes, AdminMutationResult? Failure) ResolveFinalScopes(
        IReadOnlyList<string> requestedScopes,
        bool isInteractive,
        List<string> identityLookupNames,
        HashSet<string> identityScopeSet,
        HashSet<string> apiScopeSet)
    {
        List<string> unknownScopes = requestedScopes
            .Where(scope => !identityScopeSet.Contains(scope) && !apiScopeSet.Contains(scope))
            .ToList();
        if (unknownScopes.Count > 0)
            return (null, AdminMutationResult.ValidationFailure(
                "Input.AllowedScopes",
                $"Unknown scope(s): {string.Join(", ", unknownScopes)}."));

        if (isInteractive && !identityScopeSet.Contains("openid"))
            return (null, AdminMutationResult.ValidationFailure(
                "Input.AllowedScopes",
                "The required 'openid' identity resource is not configured."));

        List<string> finalScopes = isInteractive
            ? identityLookupNames
            : requestedScopes.Where(scope => !identityScopeSet.Contains(scope)).ToList();
        return (finalScopes, null);
    }
}