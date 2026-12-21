using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Users;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IdentityServerProject.Services.Roles;

public sealed class RoleService(
    IRoleAdministrationStore store,
    PersistedGrantDbContext persistedGrantDbContext,
    IBackChannelLogoutService backChannelLogoutService,
    IAuditWriter auditWriter) : IRoleService
{
    // We pass SysAdminRole as the protected role that cannot be deleted.
    private const string ProtectedRoleName = "SysAdmin";
    private const int GrantRevocationBatchSize = 500;
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.Role);
    private readonly IAuditWriter _auditWriter = auditWriter;
    private readonly IBackChannelLogoutService _backChannelLogoutService = backChannelLogoutService;
    private readonly PersistedGrantDbContext _persistedGrantDbContext = persistedGrantDbContext;
    private readonly IRoleAdministrationStore _store = store;

    public Task<ListResult<RoleListItem>> GetRolesAsync(
        ListQuery query,
        CancellationToken cancellationToken = default) =>
        _store.GetRolesAsync(query, cancellationToken);

    public Task<RoleDetailsModel?> GetRoleAsync(RoleId roleId, CancellationToken cancellationToken = default) =>
        _store.FindRoleAsync(roleId, cancellationToken);

    public Task<RoleCreateResult> CreateRoleAsync(RoleCreateInputModel input,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.Create,
            null,
            input.Name,
            async () =>
            {
                (RoleCreateOutcome Status, RoleId? RoleId, string? ErrorMessage) outcome =
                    await _store.CreateRoleAsync(input, cancellationToken);
                switch (outcome.Status)
                {
                    case RoleCreateOutcome.NameCollision:
                        await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.NameCollision, null, input.Name,
                            "A role with that name already exists.", cancellationToken);
                        return RoleCreateResult.Failed("A role with that name already exists.");

                    case RoleCreateOutcome.ValidationFailed:
                        await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.ValidationFailed, null, input.Name,
                            outcome.ErrorMessage ?? "Validation failed.", cancellationToken);
                        return RoleCreateResult.Failed(outcome.ErrorMessage ?? "Validation failed.");
                }

                await _auditWriter.WriteAsync(new AdminAuditEvent(
                    AuditCategory.Role, AuditAction.Create, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                    outcome.RoleId, input.Name,
                    Details: "Role created"), cancellationToken);

                return RoleCreateResult.Succeeded(outcome.RoleId!.Value);
            },
            cancellationToken);

    public Task<AdminMutationResult> DeleteRoleAsync(RoleId roleId, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.Delete,
            roleId,
            roleId,
            async () =>
            {
                (RoleDeleteOutcome Status, string TargetName, IReadOnlyList<UserId> AffectedUserIds) outcome =
                    await _store.DeleteRoleAsync(roleId, ProtectedRoleName, cancellationToken);
                switch (outcome.Status)
                {
                    case RoleDeleteOutcome.RoleNotFound:
                        await _audit.AuditDeniedAsync(AuditAction.Delete, AuditReasonCode.NotFound, roleId, outcome.TargetName,
                            "Role not found.", cancellationToken);
                        return new AdminMutationResult(AdminMutationStatus.NotFound,
                            new ValidationErrorDictionary().AddError(string.Empty, "Role not found."));

                    case RoleDeleteOutcome.ProtectedRoleBlocked:
                        await _audit.AuditDeniedAsync(AuditAction.Delete, AuditReasonCode.ProtectedResource, roleId,
                            outcome.TargetName,
                            "Cannot delete protected role.", cancellationToken);
                        return AdminMutationResult.DeniedResult(string.Empty, "You cannot delete this protected role.");

                    case RoleDeleteOutcome.ValidationFailed:
                        await _audit.AuditDeniedAsync(AuditAction.Delete, AuditReasonCode.ValidationFailed, roleId,
                            outcome.TargetName,
                            "Failed to delete role.", cancellationToken);
                        return AdminMutationResult.ValidationFailure(string.Empty, "Failed to delete role.");
                }

                List<string> affectedSubjectIds = outcome.AffectedUserIds
                    .Select(id => id.Value)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                Dictionary<string, List<string>> clientIdsBySubject = affectedSubjectIds.Count > 0
                    ? await DeletePersistedGrantsAsync(affectedSubjectIds, cancellationToken)
                    : new Dictionary<string, List<string>>(StringComparer.Ordinal);

                await _auditWriter.WriteAsync(new AdminAuditEvent(
                    AuditCategory.Role, AuditAction.Delete, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                    roleId, outcome.TargetName,
                    Details: "Role deleted manually by administrator"), cancellationToken);

                // External I/O is deliberately outside both database transactions. A failed client
                // notification cannot roll back the committed role deletion, security-stamp rotations,
                // or grant deletions, and must not prevent notifying remaining affected users.
                await SendBackChannelLogoutNotificationsAsync(
                    affectedSubjectIds,
                    clientIdsBySubject,
                    cancellationToken);

                return AdminMutationResult.Success();
            },
            cancellationToken);

    private async Task<Dictionary<string, List<string>>> DeletePersistedGrantsAsync(
        IReadOnlyList<string> subjectIds,
        CancellationToken cancellationToken)
    {
        var clientIdsBySubject = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        IExecutionStrategy grantStrategy = _persistedGrantDbContext.Database.CreateExecutionStrategy();
        await grantStrategy.ExecuteAsync(async () =>
        {
            _persistedGrantDbContext.ChangeTracker.Clear();
            clientIdsBySubject.Clear();

            await using IDbContextTransaction transaction =
                await _persistedGrantDbContext.Database.BeginTransactionAsync(cancellationToken);

            foreach (string[] batch in subjectIds.Chunk(GrantRevocationBatchSize))
            {
                var pairs = await _persistedGrantDbContext.PersistedGrants
                    .Where(g => g.SubjectId != null && batch.Contains(g.SubjectId) && g.ClientId != null && g.ClientId != "")
                    .Select(g => new { g.SubjectId, g.ClientId })
                    .Distinct()
                    .ToListAsync(cancellationToken);

                foreach (var pair in pairs)
                {
                    if (!clientIdsBySubject.TryGetValue(pair.SubjectId!, out List<string>? clients))
                    {
                        clients = new List<string>();
                        clientIdsBySubject[pair.SubjectId!] = clients;
                    }

                    if (!clients.Contains(pair.ClientId!, StringComparer.Ordinal))
                        clients.Add(pair.ClientId!);
                }

                await _persistedGrantDbContext.PersistedGrants
                    .Where(g => g.SubjectId != null && batch.Contains(g.SubjectId))
                    .ExecuteDeleteAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        });

        return clientIdsBySubject;
    }

    private async Task SendBackChannelLogoutNotificationsAsync(
        IReadOnlyList<string> subjectIds,
        IReadOnlyDictionary<string, List<string>> clientIdsBySubject,
        CancellationToken cancellationToken)
    {
        foreach (string subjectId in subjectIds)
        {
            IReadOnlyCollection<string> clientIds = clientIdsBySubject.TryGetValue(subjectId, out List<string>? ids)
                ? ids
                : Array.Empty<string>();

            try
            {
                await _backChannelLogoutService.SendLogoutNotificationsAsync(new LogoutNotificationContext
                {
                    SubjectId = subjectId,
                    ClientIds = clientIds
                }, cancellationToken);
            }
            catch (Exception ex)
            {
                await _auditWriter.WriteAsync(new AdminAuditEvent(
                    AuditCategory.User, AuditAction.SendBackChannelLogout, AuditOutcome.Failed,
                    AuditReasonCode.NotificationFailure, subjectId, subjectId,
                    Details: $"Back-channel logout notification failed ({ex.GetType().Name})"), cancellationToken);
            }
        }
    }
}