using Duende.IdentityServer.Models;
using IdentityServerProject.Services.AuditLogs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PersistedGrant = Duende.IdentityServer.EntityFramework.Entities.PersistedGrant;

namespace IdentityServerProject.Services.Users;

public sealed partial class UserDetailsService
{
    public Task<UserAccessRevokeResult> RevokeUserAccessAsync(UserActionContext context,
        CancellationToken cancellationToken = default) =>
        RevokeUserAccessCoreAsync(context, cancellationToken);

    private async Task<UserAccessRevokeResult> RevokeUserAccessCoreAsync(UserActionContext context,
        CancellationToken cancellationToken)
    {
        UserId userId = context.Target;
        if (string.IsNullOrWhiteSpace(userId))
            return await DenyRevokeAccessUserNotFoundAsync(userId, cancellationToken);

        string targetName = userId.Value;
        int revokedCount = 0;
        var clientIds = new List<string>();

        try
        {
            SecurityStampRotationOutcome rotation = await _store.RotateSecurityStampAsync(context, cancellationToken);
            targetName = rotation.TargetName;

            if (rotation.Status == SecurityStampRotationStatus.UserNotFound)
                return await DenyRevokeAccessUserNotFoundAsync(userId, cancellationToken);

            if (rotation.Status == SecurityStampRotationStatus.SelfActionBlocked)
                return await DenyRevokeAccessSelfActionAsync(userId, targetName, cancellationToken);

            (revokedCount, clientIds) = await DeletePersistedGrantsAsync(userId, cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                    AuditCategory.User, AuditAction.RevokeUserAccess, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                    userId, targetName,
                    Details: $"Rotated the security stamp and revoked {revokedCount} persisted grant(s)"),
                cancellationToken);
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.RevokeUserAccess, userId, targetName, ex, cancellationToken);
            throw;
        }

        // External I/O is deliberately outside both database transactions. A failed client
        // notification cannot roll back the committed security-stamp rotation or grant deletion.
        string? warningMessage = await SendBackChannelLogoutNotificationsAsync(
            userId,
            targetName,
            clientIds,
            "Access was revoked locally, but one or more clients could not be notified.",
            cancellationToken);

        return UserAccessRevokeResult.Succeeded(revokedCount, warningMessage);
    }

    private async Task<(int RevokedCount, List<string> ClientIds)> DeletePersistedGrantsAsync(
        UserId userId,
        CancellationToken cancellationToken)
    {
        int revokedCount = 0;
        var clientIds = new List<string>();

        IExecutionStrategy grantStrategy = _persistedGrantDbContext.Database.CreateExecutionStrategy();
        await grantStrategy.ExecuteAsync(async () =>
        {
            _persistedGrantDbContext.ChangeTracker.Clear();
            await using IDbContextTransaction transaction =
                await _persistedGrantDbContext.Database.BeginTransactionAsync(cancellationToken);
            clientIds = await _persistedGrantDbContext.PersistedGrants
                .Where(g => g.SubjectId == userId && g.ClientId != null && g.ClientId != "")
                .Select(g => g.ClientId!)
                .Distinct()
                .ToListAsync(cancellationToken);

            revokedCount = await _persistedGrantDbContext.PersistedGrants
                .Where(g => g.SubjectId == userId)
                .ExecuteDeleteAsync(cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        });

        return (revokedCount, clientIds);
    }

    private async Task<string?> SendBackChannelLogoutNotificationsAsync(
        UserId userId,
        string targetName,
        IReadOnlyCollection<string> clientIds,
        string failureWarningMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            await _backChannelLogoutService.SendLogoutNotificationsAsync(new LogoutNotificationContext
            {
                SubjectId = userId,
                ClientIds = clientIds
            }, cancellationToken);
            return null;
        }
        catch (Exception ex)
        {
            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.User, AuditAction.SendBackChannelLogout, AuditOutcome.Failed,
                AuditReasonCode.NotificationFailure, userId, targetName,
                Details: $"Back-channel logout notification failed ({ex.GetType().Name})"), cancellationToken);
            return failureWarningMessage;
        }
    }

    private async Task<UserAccessRevokeResult> DenyRevokeAccessUserNotFoundAsync(UserId userId, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.RevokeUserAccess, AuditReasonCode.NotFound, userId, userId,
            "User not found.", cancellationToken);
        return UserAccessRevokeResult.Failed("User not found.");
    }

    private async Task<UserAccessRevokeResult> DenyRevokeAccessSelfActionAsync(UserId userId, string targetName, CancellationToken cancellationToken)
    {
        string message =
            "You cannot revoke your own access from this page. Ask another administrator to do this if needed.";
        await _audit.AuditDeniedAsync(AuditAction.RevokeUserAccess, AuditReasonCode.SelfAction, userId, targetName,
            message, cancellationToken);
        return UserAccessRevokeResult.Failed(message);
    }
}