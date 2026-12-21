using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Scopes;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.ApiScopes;

public sealed class ApiScopeListService(
    ConfigurationDbContext configurationDbContext,
    IScopeUsageService scopeUsageService,
    IAuditWriter auditWriter,
    IConfigurationStoreCacheInvalidator cacheInvalidator) : IApiScopeListService
{
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.ApiScope);
    private readonly IConfigurationStoreCacheInvalidator _cacheInvalidator = cacheInvalidator;
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;
    private readonly IScopeUsageService _scopeUsageService = scopeUsageService;

    public async Task<ListResult<ApiScopeListItem>> GetApiScopesAsync(
        ListQuery query,
        CancellationToken cancellationToken = default)
    {
        Pagination pagination = query.Pagination.Normalize();

        IQueryable<ApiScope> dbQuery = ApplyFilter(_configurationDbContext.ApiScopes.AsNoTracking(), query.Filter);

        int totalCount = await dbQuery.CountAsync(cancellationToken);

        List<ApiScopeListItem> items = await dbQuery
            .OrderBy(s => s.Name)
            .ThenBy(s => s.DisplayName)
            .Skip(pagination.Skip)
            .Take(pagination.PageSize)
            .Select(s => new ApiScopeListItem
            {
                Name = s.Name,
                DisplayName = s.DisplayName,
                Enabled = s.Enabled,
                ClientReferenceCount = 0
            })
            .ToListAsync(cancellationToken);

        var scopeNames = ScopeSet.FromStrings(items.Select(i => i.Name));
        ScopeUsageCounts referenceCounts =
            await _scopeUsageService.GetClientReferenceCountsAsync(scopeNames, cancellationToken);

        foreach (ApiScopeListItem item in items)
            item.ClientReferenceCount = referenceCounts[ScopeName.Create(item.Name)];

        return new ListResult<ApiScopeListItem>
        {
            Items = items,
            TotalCount = totalCount,
            PageNumber = pagination.PageNumber,
            PageSize = pagination.PageSize
        };
    }

    private readonly record struct DeleteApiScopeAttempt(
        ApiScopeDeleteResult Outcome,
        AuditReasonCode DeniedReason,
        string? DeniedDetails);

    public async Task<ApiScopeDeleteResult> DeleteApiScopeAsync(string name,
        CancellationToken cancellationToken = default)
    {
        string targetName = name;
        try
        {
            DeleteApiScopeAttempt attempt = await _configurationDbContext.ExecuteSerializableAsync(async ct =>
            {
                ApiScope? scope = await _configurationDbContext.ApiScopes
                    .FirstOrDefaultAsync(s => s.Name == name, ct);

                if (scope is null)
                {
                    targetName = name;
                    return TransactionOutcome.Rollback(new DeleteApiScopeAttempt(
                        ApiScopeDeleteResult.NotFound, AuditReasonCode.NotFound,
                        $"API Scope '{name}' was not found."));
                }

                targetName = scope.DisplayName ?? name;

                ScopeUsageCounts referenceCounts = await _scopeUsageService.GetClientReferenceCountsAsync(
                    ScopeSet.FromStrings(new[] { name }), ct);
                if (referenceCounts[ScopeName.Create(name)] > 0)
                    return TransactionOutcome.Rollback(new DeleteApiScopeAttempt(
                        ApiScopeDeleteResult.Blocked, AuditReasonCode.ReferencedResource,
                        $"API Scope '{name}' is referenced by one or more clients."));

                _configurationDbContext.ApiScopes.Remove(scope);
                return TransactionOutcome.Commit(new DeleteApiScopeAttempt(
                    ApiScopeDeleteResult.Deleted, AuditReasonCode.Succeeded, null));
            }, cancellationToken);

            if (attempt.Outcome != ApiScopeDeleteResult.Deleted)
                return await _audit.AuditDeniedAsync(
                    AuditAction.Delete, attempt.DeniedReason, name, targetName,
                    attempt.DeniedDetails, attempt.Outcome, cancellationToken);

            await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await _audit.AuditSucceededAsync(
                AuditAction.Delete, name, targetName,
                $"Deleted API Scope '{name}'", cancellationToken);
            return ApiScopeDeleteResult.Deleted;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.Delete, name, targetName, ex, cancellationToken);
            throw;
        }
    }

    private static IQueryable<ApiScope> ApplyFilter(IQueryable<ApiScope> query, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return query;

        string? escaped = LikeExtensions.EscapeLikePattern(filter.Trim());
        string pattern = $"{escaped}%";

        return query.Where(s =>
            EF.Functions.Like(s.Name, pattern) ||
            (s.DisplayName != null && EF.Functions.Like(s.DisplayName, pattern)));
    }
}