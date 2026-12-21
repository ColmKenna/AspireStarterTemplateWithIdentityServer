using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Services.Users;

public sealed class UserClaimSummary
{
    public required string Type { get; set; }
    public required string Value { get; set; }

    /// <summary>
    ///     True when this claim's type is one the admin claim editor refuses to create
    ///     (see <see cref="ReservedClaimTypePolicy" />). Such a claim predates the policy or was
    ///     written outside the admin UI, and should normally be removed.
    /// </summary>
    public bool IsReserved { get; set; }
}

public sealed class UserDetailsModel
{
    public required string Id { get; set; }
    public required string UserName { get; set; }
    public string? Email { get; set; }
    public string? FullName { get; set; }
    public bool IsLockedOut { get; set; }
    public DateTimeOffset? LockoutEnd { get; set; }
    public bool TwoFactorEnabled { get; set; }
    public List<string> AssignedRoles { get; set; } = [];
    public List<string> AllRoles { get; set; } = [];
    public List<UserClaimSummary> Claims { get; set; } = [];
    public int PersistedGrantCount { get; set; }

    /// <summary>
    ///     True when this user is the currently-authenticated administrator viewing their own account.
    /// </summary>
    public bool IsCurrentUser { get; set; }
}

public sealed class RoleChangeResult
{
    public bool Success => Status == AdminMutationStatus.Succeeded;
    public AdminMutationStatus Status { get; init; }
    public string? ReasonCode { get; init; }
    public string? ErrorMessage { get; init; }

    public static RoleChangeResult Succeeded() => new()
    {
        Status = AdminMutationStatus.Succeeded,
        ReasonCode = AuditReasonCode.Succeeded
    };

    public static RoleChangeResult Failed(
        string errorMessage,
        AuditReasonCode? reasonCode = null,
        AdminMutationStatus status = AdminMutationStatus.Denied) =>
        new()
        {
            Status = status,
            ReasonCode = reasonCode ?? AuditReasonCode.ValidationFailed,
            ErrorMessage = errorMessage
        };
}

public sealed class ClaimChangeResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }

    public static ClaimChangeResult Succeeded() => new() { Success = true };

    public static ClaimChangeResult Failed(string errorMessage) =>
        new() { Success = false, ErrorMessage = errorMessage };
}

public sealed class UserAccessRevokeResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
    public string? WarningMessage { get; init; }
    public int RevokedGrantCount { get; init; }

    public static UserAccessRevokeResult Succeeded(int revokedGrantCount, string? warningMessage = null) =>
        new() { Success = true, RevokedGrantCount = revokedGrantCount, WarningMessage = warningMessage };

    public static UserAccessRevokeResult Failed(string errorMessage) =>
        new() { Success = false, ErrorMessage = errorMessage };
}

/// <summary>
///     Manages the full account-management workspace for a single user: roles, claims, and access revocation.
/// </summary>
public interface IUserDetailsService
{
    /// <summary>
    ///     Returns full workspace details for a user by ID, including guard-relevant context
    ///     (whether the requesting admin is viewing their own account). Returns null if not found.
    /// </summary>
    Task<UserDetailsModel?> GetUserDetailsAsync(UserActionContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Returns lightweight display details (ID, username, and full name) for a user by ID,
    ///     without loading roles, claims, or persisted grant counts. Returns null if not found.
    /// </summary>
    Task<UserDisplaySummary?> GetUserDisplaySummaryAsync(UserId userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Assigns a role to a user. Returns Success = false if the user or role is not found.
    /// </summary>
    Task<RoleChangeResult> AddRoleAsync(UserId userId, string role, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Removes a role from a user. The canonical current-request actor accessor prevents an
    ///     administrator from removing their own SysAdmin role, and the last SysAdmin membership
    ///     is protected. Ordinary roles may be removed from their final holder.
    /// </summary>
    Task<RoleChangeResult> RemoveRoleAsync(UserId userId, string role, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Adds a claim (type/value pair) to a user. Rejected (Reserved-Claim Guard) when the type is
    ///     one the framework treats as an identity or authorization claim — see
    ///     <see cref="ReservedClaimTypePolicy" />.
    /// </summary>
    Task<ClaimChangeResult> AddClaimAsync(UserId userId, UserClaim claim,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Removes a matching claim (type/value pair) from a user. Reserved types may be removed —
    ///     removal only de-escalates, and pre-existing reserved claims need a cleanup path.
    /// </summary>
    Task<ClaimChangeResult> RemoveClaimAsync(UserId userId, UserClaim claim,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Revokes a user's current access by rotating the security stamp, deleting persisted grants,
    ///     and notifying affected clients. Blocked when the target is the current administrator.
    /// </summary>
    Task<UserAccessRevokeResult> RevokeUserAccessAsync(UserActionContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Resets a user's password, deletes persisted grants, and sends back-channel logout notifications
    ///     to affected clients.
    /// </summary>
    Task<PasswordResetResult> ResetPasswordAsync(UserId userId, string newPassword,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Turns off two-factor sign-in for a user who has lost their authenticator app and recovery codes, and
    ///     ends their sessions. Blocked when the target is the current administrator.
    /// </summary>
    Task<TwoFactorResetResult> ResetTwoFactorAsync(UserActionContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Suspends a user by setting their lockout end date to the maximum value. Blocked when the target is the current
    ///     administrator.
    /// </summary>
    Task<UserSuspendResult> SuspendUserAsync(UserActionContext context, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Unlocks a locked-out user account.
    /// </summary>
    Task<UserUnlockResult> UnlockUserAsync(UserId userId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Deletes a user account entirely. Blocked when the target is the current administrator.
    /// </summary>
    Task<UserDeleteResult> DeleteUserAsync(UserActionContext context, CancellationToken cancellationToken = default);
}

public sealed class PasswordResetResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
    public string? WarningMessage { get; init; }

    public static PasswordResetResult Succeeded(string? warningMessage = null) =>
        new() { Success = true, WarningMessage = warningMessage };

    public static PasswordResetResult Failed(string errorMessage) =>
        new() { Success = false, ErrorMessage = errorMessage };
}

public sealed class TwoFactorResetResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }

    public static TwoFactorResetResult Succeeded() => new() { Success = true };

    public static TwoFactorResetResult Failed(string errorMessage) =>
        new() { Success = false, ErrorMessage = errorMessage };
}

public sealed class UserSuspendResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }

    public static UserSuspendResult Succeeded() => new() { Success = true };

    public static UserSuspendResult Failed(string errorMessage) =>
        new() { Success = false, ErrorMessage = errorMessage };
}

public sealed class UserDeleteResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }

    public static UserDeleteResult Succeeded() => new() { Success = true };

    public static UserDeleteResult Failed(string errorMessage) =>
        new() { Success = false, ErrorMessage = errorMessage };
}