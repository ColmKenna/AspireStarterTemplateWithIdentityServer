using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Scopes;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.IdentityResources;

public sealed class IdentityResourceListService(
    ConfigurationDbContext configurationDbContext,
    IScopeUsageService scopeUsageService,
    IAuditWriter auditWriter,
    IConfigurationStoreCacheInvalidator cacheInvalidator) : IIdentityResourceListService
{
    private readonly IAuditWriter _auditWriter = auditWriter;
    private readonly IConfigurationStoreCacheInvalidator _cacheInvalidator = cacheInvalidator;
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;
    private readonly IScopeUsageService _scopeUsageService = scopeUsageService;

    public async Task<ListResult<IdentityResourceListItem>> GetIdentityResourcesAsync(
        ListQuery query,
        CancellationToken cancellationToken = default)
    {
        Pagination pagination = query.Pagination.Normalize();

        IQueryable<IdentityResource> dbQuery =
            ApplyFilter(_configurationDbContext.IdentityResources.AsNoTracking(), query.Filter);

        int totalCount = await dbQuery.CountAsync(cancellationToken);

        List<IdentityResourceListItem> items = await dbQuery
            .OrderBy(r => r.Name)
            .ThenBy(r => r.DisplayName)
            .Skip(pagination.Skip)
            .Take(pagination.PageSize)
            .Select(r => new IdentityResourceListItem
            {
                Name = r.Name,
                DisplayName = r.DisplayName,
                Description = r.Description,
                Enabled = r.Enabled,
                Required = r.Required,
                Emphasize = r.Emphasize,
                ShowInDiscoveryDocument = r.ShowInDiscoveryDocument,
                UserClaimsCount = r.UserClaims.Count,
                NonEditable = r.NonEditable,
                ClientReferenceCount = 0
            })
            .ToListAsync(cancellationToken);

        var scopeNames = ScopeSet.FromStrings(items.Select(i => i.Name));
        ScopeUsageCounts referenceCounts =
            await _scopeUsageService.GetClientReferenceCountsAsync(scopeNames, cancellationToken);

        foreach (IdentityResourceListItem item in items)
            item.ClientReferenceCount = referenceCounts[ScopeName.Create(item.Name)];

        return new ListResult<IdentityResourceListItem>
        {
            Items = items,
            TotalCount = totalCount,
            PageNumber = pagination.PageNumber,
            PageSize = pagination.PageSize
        };
    }

    private readonly record struct DeleteIdentityResourceAttempt(
        IdentityResourceDeleteResult Outcome,
        AuditReasonCode DeniedReason,
        string? DeniedDetails);

    public async Task<IdentityResourceDeleteResult> DeleteIdentityResourceAsync(string name,
        CancellationToken cancellationToken = default)
    {
        if (BuiltInIdentityResourcePolicy.IsProtectedName(name))
            return await DenyProtectedNameBlockedAsync(name, cancellationToken);

        string targetName = name;
        try
        {
            DeleteIdentityResourceAttempt attempt = await _configurationDbContext.ExecuteSerializableAsync(async ct =>
            {
                IdentityResource? resource = await _configurationDbContext.IdentityResources
                    .Include(r => r.UserClaims)
                    .FirstOrDefaultAsync(r => r.Name == name, ct);

                if (resource is null)
                {
                    targetName = name;
                    return TransactionOutcome.Rollback(new DeleteIdentityResourceAttempt(
                        IdentityResourceDeleteResult.NotFound, AuditReasonCode.NotFound,
                        $"Identity Resource '{name}' was not found."));
                }

                targetName = resource.DisplayName ?? name;

                if (resource.NonEditable)
                    return TransactionOutcome.Rollback(new DeleteIdentityResourceAttempt(
                        IdentityResourceDeleteResult.Blocked, AuditReasonCode.ProtectedResource,
                        $"Identity Resource '{name}' is not editable."));

                ScopeUsageCounts referenceCounts = await _scopeUsageService.GetClientReferenceCountsAsync(
                    ScopeSet.FromStrings(new[] { name }), ct);
                if (referenceCounts[ScopeName.Create(name)] > 0)
                    return TransactionOutcome.Rollback(new DeleteIdentityResourceAttempt(
                        IdentityResourceDeleteResult.Blocked, AuditReasonCode.ReferencedResource,
                        $"Identity Resource '{name}' is referenced by one or more clients."));

                _configurationDbContext.IdentityResources.Remove(resource);
                return TransactionOutcome.Commit(new DeleteIdentityResourceAttempt(
                    IdentityResourceDeleteResult.Deleted, AuditReasonCode.Succeeded, null));
            }, cancellationToken);

            if (attempt.Outcome != IdentityResourceDeleteResult.Deleted)
            {
                await _auditWriter.WriteAsync(new AdminAuditEvent(
                    AuditCategory.IdentityResource, AuditAction.Delete, AuditOutcome.Denied,
                    attempt.DeniedReason,
                    name, targetName, Details: attempt.DeniedDetails), cancellationToken);
                return attempt.Outcome;
            }

            await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.IdentityResource, AuditAction.Delete, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                name, targetName,
                Details: $"Deleted Identity Resource '{name}'"), cancellationToken);
            return IdentityResourceDeleteResult.Deleted;
        }
        catch (Exception ex)
        {
            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.IdentityResource, AuditAction.Delete, AuditOutcome.Failed,
                AuditReasonCode.PersistenceFailure,
                name, targetName, Details: $"Unexpected error ({ex.GetType().Name})"), cancellationToken);
            throw;
        }
    }

    private async Task<IdentityResourceDeleteResult> DenyProtectedNameBlockedAsync(string name, CancellationToken cancellationToken)
    {
        await _auditWriter.WriteAsync(new AdminAuditEvent(
            AuditCategory.IdentityResource, AuditAction.Delete, AuditOutcome.Denied,
            AuditReasonCode.ProtectedResource,
            name, name, Details: $"'{name}' is a protected identity resource name."), cancellationToken);
        return IdentityResourceDeleteResult.Blocked;
    }

    private static IQueryable<IdentityResource> ApplyFilter(IQueryable<IdentityResource> query, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return query;

        string? escaped = LikeExtensions.EscapeLikePattern(filter.Trim());
        string pattern = $"{escaped}%";

        return query.Where(r => EF.Functions.Like(r.Name, pattern) ||
                                (r.DisplayName != null && EF.Functions.Like(r.DisplayName, pattern)));
    }
}