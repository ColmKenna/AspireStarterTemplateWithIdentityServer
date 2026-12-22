using Duende.IdentityServer.EntityFramework.DbContexts;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.Scopes;

internal readonly record struct ScopedResourceDeleteBehavior<TEntity, TResult>(
    string ResourceLabel,
    TResult DeletedResult,
    TResult NotFoundResult,
    TResult BlockedResult,
    Func<CancellationToken, Task<TEntity?>> LoadEntityAsync,
    Func<TEntity, string?> GetDisplayName,
    Action<TEntity> RemoveEntity,
    Func<TEntity, (AuditReasonCode Reason, string Details)?>? CheckBlocked = null)
    where TEntity : class
    where TResult : struct, Enum;

internal static class ScopeResourceWorkflowHelper
{
    public static async Task<AdminMutationResult?> ValidateCreateNameAsync(
        CategoryAuditHelper audit,
        string name,
        string targetName,
        string nameLabel,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            string message = $"{nameLabel} name is required.";
            return await audit.AuditDeniedAsync(
                AuditAction.Create, AuditReasonCode.ValidationFailed, name, targetName,
                message, AdminMutationResult.ValidationFailure(string.Empty, message), cancellationToken);
        }

        if (!ScopeValidationHelper.IsValidScopeName(name))
        {
            string message = $"{nameLabel} name contains invalid characters. Spaces are not allowed.";
            return await audit.AuditDeniedAsync(
                AuditAction.Create, AuditReasonCode.ValidationFailed, name, targetName,
                message, AdminMutationResult.ValidationFailure(string.Empty, message), cancellationToken);
        }

        return null;
    }

    public static async Task<AdminMutationResult?> CheckCreateNameCollisionAsync(
        ConfigurationDbContext dbContext,
        CategoryAuditHelper audit,
        string name,
        string targetName,
        bool checkIdentityResourcesFirst,
        string apiScopeCollisionMessage,
        CancellationToken cancellationToken)
    {
        const string identityResourceCollisionMessage = "An identity resource with this name already exists.";

        if (checkIdentityResourcesFirst && await dbContext.IdentityResources
                .AsNoTracking()
                .AnyAsync(r => r.Name == name, cancellationToken))
            return await audit.AuditDeniedAsync(
                AuditAction.Create, AuditReasonCode.NameCollision, name, targetName,
                identityResourceCollisionMessage,
                AdminMutationResult.ConflictResult(string.Empty, identityResourceCollisionMessage),
                cancellationToken);

        if (await dbContext.ApiScopes
                .AsNoTracking()
                .AnyAsync(s => s.Name == name, cancellationToken))
            return await audit.AuditDeniedAsync(
                AuditAction.Create, AuditReasonCode.NameCollision, name, targetName,
                apiScopeCollisionMessage,
                AdminMutationResult.ConflictResult(string.Empty, apiScopeCollisionMessage),
                cancellationToken);

        if (!checkIdentityResourcesFirst && await dbContext.IdentityResources
                .AsNoTracking()
                .AnyAsync(r => r.Name == name, cancellationToken))
            return await audit.AuditDeniedAsync(
                AuditAction.Create, AuditReasonCode.NameCollision, name, targetName,
                identityResourceCollisionMessage,
                AdminMutationResult.ConflictResult(string.Empty, identityResourceCollisionMessage),
                cancellationToken);

        return null;
    }

    public static async Task<TResult> DeleteScopedResourceAsync<TEntity, TResult>(
        ConfigurationDbContext dbContext,
        IScopeUsageService scopeUsageService,
        IConfigurationStoreCacheInvalidator cacheInvalidator,
        CategoryAuditHelper audit,
        string name,
        ScopedResourceDeleteBehavior<TEntity, TResult> behavior,
        CancellationToken cancellationToken)
        where TEntity : class
        where TResult : struct, Enum
    {
        string targetName = name;
        try
        {
            DeleteAttempt<TResult> attempt = await dbContext.ExecuteSerializableAsync(async ct =>
            {
                TEntity? entity = await behavior.LoadEntityAsync(ct);

                if (entity is null)
                {
                    targetName = name;
                    return TransactionOutcome.Rollback(new DeleteAttempt<TResult>(
                        behavior.NotFoundResult, AuditReasonCode.NotFound,
                        $"{behavior.ResourceLabel} '{name}' was not found."));
                }

                targetName = behavior.GetDisplayName(entity) ?? name;

                if (behavior.CheckBlocked?.Invoke(entity) is { } blocked)
                    return TransactionOutcome.Rollback(new DeleteAttempt<TResult>(
                        behavior.BlockedResult, blocked.Reason, blocked.Details));

                ScopeUsageCounts referenceCounts = await scopeUsageService.GetClientReferenceCountsAsync(
                    ScopeSet.FromStrings([name]), ct);
                if (referenceCounts[ScopeName.Create(name)] > 0)
                    return TransactionOutcome.Rollback(new DeleteAttempt<TResult>(
                        behavior.BlockedResult, AuditReasonCode.ReferencedResource,
                        $"{behavior.ResourceLabel} '{name}' is referenced by one or more clients."));

                behavior.RemoveEntity(entity);
                return TransactionOutcome.Commit(new DeleteAttempt<TResult>(
                    behavior.DeletedResult, AuditReasonCode.Succeeded, null));
            }, cancellationToken);

            if (!EqualityComparer<TResult>.Default.Equals(attempt.Outcome, behavior.DeletedResult))
                return await audit.AuditDeniedAsync(
                    AuditAction.Delete, attempt.DeniedReason, name, targetName,
                    attempt.DeniedDetails, attempt.Outcome, cancellationToken);

            await cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await audit.AuditSucceededAsync(
                AuditAction.Delete, name, targetName,
                $"Deleted {behavior.ResourceLabel} '{name}'", cancellationToken);
            return behavior.DeletedResult;
        }
        catch (Exception ex)
        {
            await audit.AuditFailedAsync(AuditAction.Delete, name, targetName, ex, cancellationToken);
            throw;
        }
    }

    private readonly record struct DeleteAttempt<TResult>(
        TResult Outcome,
        AuditReasonCode DeniedReason,
        string? DeniedDetails);
}
