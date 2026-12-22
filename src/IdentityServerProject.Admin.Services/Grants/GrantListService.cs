using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Users;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.Grants;

public sealed class GrantListService(
    PersistedGrantDbContext persistedGrantDbContext,
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    TimeProvider timeProvider) : IGrantListService
{
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.Grant);
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;
    private readonly PersistedGrantDbContext _persistedGrantDbContext = persistedGrantDbContext;
    private readonly TimeProvider _timeProvider = timeProvider;

    public async Task<ListResult<GrantListItem>> GetGrantsAsync(
        GrantFilter? filter = null, Pagination pagination = default, CancellationToken cancellationToken = default)
    {
        pagination = pagination.Normalize();
        IQueryable<PersistedGrant> query = ApplyGrantFilters(
            _persistedGrantDbContext.PersistedGrants.AsNoTracking(), filter);

        int totalCount = await query.CountAsync(cancellationToken);
        List<GrantListRow> grantsOnPage = await query
            .OrderByDescending(g => g.CreationTime)
            .ThenByDescending(g => g.Id)
            .Skip(pagination.Skip)
            .Take(pagination.PageSize)
            .Select(g => new GrantListRow(g.Key, g.Type, g.SubjectId, g.SessionId, g.ClientId,
                g.Description, g.CreationTime, g.Expiration))
            .ToListAsync(cancellationToken);

        Dictionary<string, string?> clientNames = await LoadClientNamesAsync(grantsOnPage, cancellationToken);
        DateTime currentUtc = _timeProvider.GetUtcNow().UtcDateTime;
        List<GrantListItem> items = grantsOnPage.Select(g => MapGrantListItem(g, clientNames, currentUtc)).ToList();

        return new ListResult<GrantListItem>
        {
            Items = items, TotalCount = totalCount, PageNumber = pagination.PageNumber, PageSize = pagination.PageSize
        };
    }

    private static IQueryable<PersistedGrant> ApplyGrantFilters(
        IQueryable<PersistedGrant> query,
        GrantFilter? filter)
    {
        string? subjectIdStr = filter?.SubjectId?.Value;
        if (!string.IsNullOrWhiteSpace(subjectIdStr))
        {
            string? escapedSubjectId = LikeExtensions.EscapeLikePattern(subjectIdStr.Trim());
            query = query.Where(g => g.SubjectId != null && EF.Functions.Like(g.SubjectId, $"{escapedSubjectId}%"));
        }

        string? clientIdStr = filter?.ClientId?.Value;
        if (!string.IsNullOrWhiteSpace(clientIdStr))
        {
            string? escapedClientId = LikeExtensions.EscapeLikePattern(clientIdStr.Trim());
            query = query.Where(g => EF.Functions.Like(g.ClientId, $"{escapedClientId}%"));
        }

        if (!string.IsNullOrWhiteSpace(filter?.TypeFilter))
        {
            string? escapedGrantType = LikeExtensions.EscapeLikePattern(filter.TypeFilter.Trim());
            query = query.Where(g => EF.Functions.Like(g.Type, $"{escapedGrantType}%"));
        }

        return query;
    }

    private async Task<Dictionary<string, string?>> LoadClientNamesAsync(
        IReadOnlyCollection<GrantListRow> grantsOnPage,
        CancellationToken cancellationToken)
    {
        List<string> clientIdsOnPage = grantsOnPage
            .Select(g => g.ClientId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct()
            .ToList();

        if (clientIdsOnPage.Count == 0)
            return [];

        return await _configurationDbContext.Clients
            .AsNoTracking()
            .Where(c => clientIdsOnPage.Contains(c.ClientId))
            .ToDictionaryAsync(c => c.ClientId, c => (string?)c.ClientName, cancellationToken);
    }

    private static GrantListItem MapGrantListItem(
        GrantListRow grant,
        IReadOnlyDictionary<string, string?> clientNames,
        DateTime currentUtc) =>
        new()
        {
            Key = GrantKey.Create(grant.Key),
            Type = grant.Type,
            SubjectId = grant.SubjectId is not null ? UserId.Create(grant.SubjectId) : null,
            SessionId = grant.SessionId,
            ClientId = ClientId.Create(grant.ClientId),
            ClientName = clientNames.TryGetValue(grant.ClientId, out string? name) && !string.IsNullOrWhiteSpace(name)
                ? name
                : grant.ClientId,
            Description = grant.Description,
            CreationTime = grant.CreationTime,
            Expiration = grant.Expiration,
            ExpirationFormatted = FormatRelativeExpiration(grant.Expiration, currentUtc),
            IsExpired = grant.Expiration.HasValue && grant.Expiration.Value <= currentUtc
        };

    public static string FormatRelativeExpiration(DateTime? expiration, DateTime utcNow)
    {
        if (!expiration.HasValue)
            return "Never";

        TimeSpan diff = expiration.Value - utcNow;

        if (diff <= TimeSpan.Zero)
            return "Expired";

        if (diff.TotalDays >= 1)
        {
            int days = (int)Math.Round(diff.TotalDays);
            return $"in {days} day{(days == 1 ? "" : "s")}";
        }

        if (diff.TotalHours >= 1)
        {
            int hours = (int)Math.Round(diff.TotalHours);
            return $"in {hours} hour{(hours == 1 ? "" : "s")}";
        }

        int minutes = Math.Max(1, (int)Math.Round(diff.TotalMinutes));
        return $"in {minutes} minute{(minutes == 1 ? "" : "s")}";
    }

    public Task<RevokeGrantResult> RevokeGrantAsync(GrantKey key, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.Revoke,
            key.Value ?? string.Empty,
            key.Value ?? string.Empty,
            () => RevokeGrantCoreAsync(key, cancellationToken),
            cancellationToken);

    private async Task<RevokeGrantResult> RevokeGrantCoreAsync(GrantKey key,
        CancellationToken cancellationToken = default)
    {
        string keyStr = key.Value ?? string.Empty;
        PersistedGrant? grant = await _persistedGrantDbContext.PersistedGrants
            .FirstOrDefaultAsync(g => g.Key == keyStr, cancellationToken);

        if (grant is null)
        {
            await _audit.AuditDeniedAsync(AuditAction.Revoke, AuditReasonCode.NotFound,
                keyStr, keyStr, "Grant not found.", cancellationToken);
            return RevokeGrantResult.NotFound;
        }

        try
        {
            _persistedGrantDbContext.PersistedGrants.Remove(grant);
            await _persistedGrantDbContext.SaveChangesAsync(cancellationToken);

            await _audit.AuditSucceededAsync(
                AuditAction.Revoke, keyStr, grant.SubjectId ?? keyStr,
                $"Revoked grant for client '{grant.ClientId}'", cancellationToken);

            return RevokeGrantResult.Revoked;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.Revoke, keyStr, keyStr, ex, cancellationToken);
            throw;
        }
    }

    private sealed record GrantListRow(
        string Key,
        string Type,
        string? SubjectId,
        string? SessionId,
        string ClientId,
        string? Description,
        DateTime CreationTime,
        DateTime? Expiration);
}