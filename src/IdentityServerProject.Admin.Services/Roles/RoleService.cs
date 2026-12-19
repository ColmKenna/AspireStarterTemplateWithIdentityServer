using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Services.Roles;

public sealed class RoleService(
    IRoleAdministrationStore store,
    IAuditWriter auditWriter) : IRoleService
{
    // We pass SysAdminRole as the protected role that cannot be deleted.
    private const string ProtectedRoleName = "SysAdmin";
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.Role);
    private readonly IAuditWriter _auditWriter = auditWriter;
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
                (RoleDeleteOutcome Status, string TargetName) outcome =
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

                await _auditWriter.WriteAsync(new AdminAuditEvent(
                    AuditCategory.Role, AuditAction.Delete, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                    roleId, outcome.TargetName,
                    Details: "Role deleted manually by administrator"), cancellationToken);

                return AdminMutationResult.Success();
            },
            cancellationToken);
}