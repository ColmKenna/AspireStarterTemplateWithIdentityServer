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
    private readonly IAuditWriter _auditWriter = auditWriter;
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;
    private readonly PersistedGrantDbContext _persistedGrantDbContext = persistedGrantDbContext;
    private readonly TimeProvider _timeProvider = timeProvider;

    public async Task<ListResult<GrantListItem>> GetGrantsAsync(
        GrantFilter? filter = null,
        Pagination pagination = default,
        CancellationToken cancellationToken = default)
    {
        pagination = pagination.Normalize();

        IQueryable<PersistedGrant> query = _persistedGrantDbContext.PersistedGrants.AsNoTracking();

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

        int totalCount = await query.CountAsync(cancellationToken);

        List<GrantListRow> grantsOnPage = await query
            .OrderByDescending(g => g.CreationTime)
            .ThenByDescending(g => g.Id)
            .Skip(pagination.Skip)
            .Take(pagination.PageSize)
            .Select(g => new GrantListRow(
                g.Key,
                g.Type,
                g.SubjectId,
                g.SessionId,
                g.ClientId,
                g.Description,
                g.CreationTime,
                g.Expiration))
            .ToListAsync(cancellationToken);

        var clientIdsOnPage = grantsOnPage
            .Select(g => g.ClientId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct()
            .ToList();

        var clientNames = new Dictionary<string, string?>();
        if (clientIdsOnPage.Count > 0)
            clientNames = await _configurationDbContext.Clients
                .AsNoTracking()
                .Where(c => clientIdsOnPage.Contains(c.ClientId))
                .ToDictionaryAsync(c => c.ClientId, c => (string?)c.ClientName, cancellationToken);

        DateTime currentUtc = _timeProvider.GetUtcNow().UtcDateTime;

        var items = grantsOnPage.Select(g => new GrantListItem
        {
            Key = GrantKey.Create(g.Key),
            Type = g.Type,
            SubjectId = g.SubjectId is not null ? UserId.Create(g.SubjectId) : null,
            SessionId = g.SessionId,
            ClientId = ClientId.Create(g.ClientId),
            ClientName = clientNames.TryGetValue(g.ClientId, out string? name) && !string.IsNullOrWhiteSpace(name)
                ? name
                : g.ClientId,
            Description = g.Description,
            CreationTime = g.CreationTime,
            Expiration = g.Expiration,
            ExpirationFormatted = FormatRelativeExpiration(g.Expiration, currentUtc),
            IsExpired = g.Expiration.HasValue && g.Expiration.Value <= currentUtc
        }).ToList();

        return new ListResult<GrantListItem>
        {
            Items = items,
            TotalCount = totalCount,
            PageNumber = pagination.PageNumber,
            PageSize = pagination.PageSize
        };
    }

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

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.Grant, AuditAction.Revoke, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                keyStr, grant.SubjectId ?? keyStr,
                Details: $"Revoked grant for client '{grant.ClientId}'"), cancellationToken);

            return RevokeGrantResult.Revoked;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.Revoke, keyStr, keyStr, ex, cancellationToken);
            throw;
        }
    }

    public Task<int> RevokeGrantsBySubjectAsync(UserId subjectId, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.BulkRevoke,
            subjectId.Value ?? string.Empty,
            subjectId.Value ?? string.Empty,
            () => RevokeGrantsBySubjectCoreAsync(subjectId, cancellationToken),
            cancellationToken);

    private async Task<int> RevokeGrantsBySubjectCoreAsync(UserId subjectId,
        CancellationToken cancellationToken = default)
    {
        string subjectIdStr = subjectId.Value ?? string.Empty;
        if (string.IsNullOrWhiteSpace(subjectIdStr))
            // Internal misuse guard, not a real admin action attempt - nothing to audit.
            return 0;

        try
        {
            int revokedCount = await _persistedGrantDbContext.PersistedGrants
                .Where(g => g.SubjectId == subjectIdStr)
                .ExecuteDeleteAsync(cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.Grant, AuditAction.BulkRevoke, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                subjectIdStr, subjectIdStr,
                Details: $"Revoked {revokedCount} persisted grant(s) for subject '{subjectIdStr}'"), cancellationToken);

            return revokedCount;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.BulkRevoke, subjectIdStr, subjectIdStr, ex, cancellationToken);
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