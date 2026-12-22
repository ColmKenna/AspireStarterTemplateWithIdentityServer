using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Services.Users;

public sealed partial class UserDetailsService
{
    public Task<RoleChangeResult> AddRoleAsync(UserId userId, string role,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.AddRole,
            userId.Value,
            userId.Value,
            () => AddRoleCoreAsync(userId, role ?? string.Empty, cancellationToken),
            cancellationToken);

    private async Task<RoleChangeResult> AddRoleCoreAsync(UserId userId, string role,
        CancellationToken cancellationToken)
    {
        RoleAdditionOutcome outcome = await _store.AddRoleAsync(userId, role, cancellationToken);

        switch (outcome.Status)
        {
            case RoleAdditionStatus.UserNotFound:
                await _audit.AuditDeniedAsync(AuditAction.AddRole, AuditReasonCode.NotFound, userId, outcome.TargetName,
                    "User not found.", cancellationToken);
                return RoleChangeResult.Failed("User not found.");

            case RoleAdditionStatus.RoleNotFound:
                await _audit.AuditDeniedAsync(AuditAction.AddRole, AuditReasonCode.NotFound, userId, outcome.TargetName,
                    "Role not found.", cancellationToken);
                return RoleChangeResult.Failed("Role not found.");

            case RoleAdditionStatus.AlreadyMember:
                return RoleChangeResult.Succeeded();

            case RoleAdditionStatus.ValidationFailed:
                await _audit.AuditDeniedAsync(AuditAction.AddRole, AuditReasonCode.ValidationFailed, userId,
                    outcome.TargetName,
                    outcome.ErrorMessage!, cancellationToken);
                return RoleChangeResult.Failed(outcome.ErrorMessage!);
        }

        await _audit.AuditSucceededAsync(
            AuditAction.AddRole, userId, outcome.TargetName,
            $"Added role '{role}'", cancellationToken);

        return RoleChangeResult.Succeeded();
    }

    public Task<RoleChangeResult> RemoveRoleAsync(UserId userId, string role,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.RemoveRole,
            userId.Value,
            userId.Value,
            () => RemoveRoleCoreAsync(userId, role, cancellationToken),
            cancellationToken);

    private async Task<RoleChangeResult> RemoveRoleCoreAsync(UserId userId, string role,
        CancellationToken cancellationToken)
    {
        var actorId = UserId.Create(AuditActorResolver.Resolve(_httpContextAccessor.HttpContext?.User).SubjectId);
        RoleRemovalOutcome outcome = await _store.RemoveRoleAsync(
            userId, role, ProtectedAdminRoles.SysAdmin, actorId, cancellationToken);

        if (MapRemoveRoleDenial(outcome) is (AuditReasonCode reasonCode, string message, RoleChangeResult denial))
            return await _audit.AuditDeniedAsync(
                AuditAction.RemoveRole, reasonCode, userId.Value, outcome.TargetName,
                message, denial, cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.RemoveRole, userId.Value, outcome.TargetName,
            outcome.RoleWasRemoved ? $"Removed role '{role}'" : $"Role '{role}' was not assigned",
            cancellationToken);

        if (outcome.RoleWasRemoved)
            // This runs after the role transaction commits. Its own durable mutations complete
            // before any back-channel call is made.
            await RevokeUserAccessAsync(new UserActionContext(userId, null), cancellationToken);

        return RoleChangeResult.Succeeded();
    }

    private static (AuditReasonCode ReasonCode, string Message, RoleChangeResult Result)? MapRemoveRoleDenial(
        RoleRemovalOutcome outcome) =>
        outcome.Status switch
        {
            RoleRemovalStatus.UserNotFound => (AuditReasonCode.NotFound, "User not found.",
                RoleChangeResult.Failed("User not found.", AuditReasonCode.NotFound, AdminMutationStatus.NotFound)),
            RoleRemovalStatus.RoleNotFound => (AuditReasonCode.NotFound, "Role not found.",
                RoleChangeResult.Failed("Role not found.", AuditReasonCode.NotFound, AdminMutationStatus.NotFound)),
            RoleRemovalStatus.SelfDemotionBlocked => (AuditReasonCode.SelfDemotion,
                "You cannot remove your own SysAdmin role. Ask another administrator to do this if needed.",
                RoleChangeResult.Failed(
                    "You cannot remove your own SysAdmin role. Ask another administrator to do this if needed.",
                    AuditReasonCode.SelfDemotion)),
            RoleRemovalStatus.LastProtectedMemberBlocked => (AuditReasonCode.LastAdministrator,
                $"'{outcome.TargetName}' is the last SysAdmin. Assign the role to another user before removing it here.",
                RoleChangeResult.Failed(
                    $"'{outcome.TargetName}' is the last SysAdmin. Assign the role to another user before removing it here.",
                    AuditReasonCode.LastAdministrator)),
            // The caller's pattern match treats a null message as "not denied".
            RoleRemovalStatus.ValidationFailed => (AuditReasonCode.ValidationFailed,
                outcome.ErrorMessage ?? "Validation failed.",
                RoleChangeResult.Failed(outcome.ErrorMessage ?? "Validation failed.", AuditReasonCode.ValidationFailed,
                    AdminMutationStatus.ValidationFailed)),
            _ => null
        };
}