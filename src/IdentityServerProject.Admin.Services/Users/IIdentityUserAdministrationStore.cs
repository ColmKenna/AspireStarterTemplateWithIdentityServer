using IdentityServerProject.Services.AuditLogs;

namespace IdentityServerProject.Services.Users;

/// <summary>
///     A user's roles, claims, and profile fields, projected for the Admin &gt; Users &gt; Details
///     workspace. Persisted-grant count is deliberately excluded: it comes from the Duende operational store,
///     which the library already reaches directly.
/// </summary>
public sealed record UserAccountDetails(
    UserId Id,
    string UserName,
    string? Email,
    string? FullName,
    bool IsLockedOut,
    DateTimeOffset? LockoutEnd,
    bool TwoFactorEnabled,
    IReadOnlyList<string> AssignedRoles,
    IReadOnlyList<string> AllRoles,
    IReadOnlyList<UserClaim> Claims);

/// <summary>
///     Lightweight user display projection (ID, username, and full name) for views such as
///     password reset that do not need roles, claims, or operational grant counts.
/// </summary>
public sealed record UserDisplaySummary(
    UserId Id,
    string UserName,
    string? FullName);

public enum RoleAdditionStatus
{
    Added,
    AlreadyMember,
    UserNotFound,
    RoleNotFound,
    ValidationFailed
}

public sealed record RoleAdditionOutcome(RoleAdditionStatus Status, string TargetName, string? ErrorMessage);

public enum RoleRemovalStatus
{
    /// <summary>Removed, or the user was already not a member (idempotent no-op).</summary>
    Succeeded,
    UserNotFound,
    RoleNotFound,
    SelfDemotionBlocked,
    LastProtectedMemberBlocked,
    ValidationFailed
}

public sealed record RoleRemovalOutcome(
    RoleRemovalStatus Status,
    string TargetName,
    bool RoleWasRemoved,
    string? ErrorMessage);

public enum ClaimMutationStatus
{
    Applied,
    AlreadyExists,
    UserNotFound,
    ValidationFailed
}

public sealed record ClaimMutationOutcome(ClaimMutationStatus Status, string TargetName, string? ErrorMessage);

public enum SecurityStampRotationStatus
{
    Succeeded,
    UserNotFound,
    SelfActionBlocked
}

public sealed record SecurityStampRotationOutcome(SecurityStampRotationStatus Status, string TargetName);

public enum PasswordResetStatus
{
    Succeeded,
    UserNotFound,
    ValidationFailed
}

public sealed record PasswordResetOutcome(PasswordResetStatus Status, string TargetName, string? ErrorMessage);

public enum TwoFactorResetStatus
{
    Succeeded,
    UserNotFound,
    SelfActionBlocked,
    ValidationFailed
}

public sealed record TwoFactorResetOutcome(TwoFactorResetStatus Status, string TargetName, string? ErrorMessage = null);

public sealed record UserUnlockOutcome(UserUnlockResult Result, string TargetName);

public sealed record UserCreateOutcome(UserCreateResult Result, AuditReasonCode ReasonCode);

public enum UserSuspendStatus
{
    Succeeded,
    UserNotFound,
    SelfActionBlocked,
    ValidationFailed
}

public sealed record UserSuspendOutcome(UserSuspendStatus Status, string TargetName, string? ErrorMessage = null);

public enum UserDeleteStatus
{
    Succeeded,
    UserNotFound,
    SelfActionBlocked,
    ValidationFailed
}

public sealed record UserDeleteOutcome(UserDeleteStatus Status, string TargetName, string? ErrorMessage = null);

/// <summary>
///     Host-owned persistence for Identity user administration: listing, unlock, creation, role and
///     claim mutation (including the protected-admin invariants — self-demotion and last-administrator
///     protection — that must be enforced inside the same transaction as the membership check), and
///     session-revocation's security-stamp rotation. Persisted-grant deletion is deliberately excluded:
///     it is Duende operational-store data the library already reaches directly.
/// </summary>
public interface IIdentityUserAdministrationStore
{
    Task<ListResult<UserListItem>> GetUsersAsync(
        ListQuery query,
        CancellationToken cancellationToken = default);

    Task<UserUnlockOutcome> UnlockUserAsync(
        UserId userId, CancellationToken cancellationToken = default);

    Task<UserCreateOutcome> CreateUserAsync(
        UserCreateInputModel input, CancellationToken cancellationToken = default);

    Task<UserAccountDetails?> FindUserDetailsAsync(UserId userId, CancellationToken cancellationToken = default);

    Task<UserDisplaySummary?> FindUserDisplaySummaryAsync(UserId userId, CancellationToken cancellationToken = default);

    Task<RoleAdditionOutcome> AddRoleAsync(UserId userId, string role, CancellationToken cancellationToken = default);

    Task<RoleRemovalOutcome> RemoveRoleAsync(
        UserId userId,
        string role,
        string protectedRoleName,
        UserId? actingUserId,
        CancellationToken cancellationToken = default);

    Task<ClaimMutationOutcome> AddClaimAsync(
        UserId userId, UserClaim claim, CancellationToken cancellationToken = default);

    Task<ClaimMutationOutcome> RemoveClaimAsync(
        UserId userId, UserClaim claim, CancellationToken cancellationToken = default);

    Task<SecurityStampRotationOutcome> RotateSecurityStampAsync(
        UserActionContext context, CancellationToken cancellationToken = default);

    Task<TwoFactorResetOutcome> ResetTwoFactorAsync(
        UserActionContext context, CancellationToken cancellationToken = default);

    Task<PasswordResetOutcome> ResetPasswordAsync(
        UserId userId, string newPassword, CancellationToken cancellationToken = default);

    Task<UserSuspendOutcome> SuspendUserAsync(
        UserActionContext context, CancellationToken cancellationToken = default);

    Task<UserDeleteOutcome> DeleteUserAsync(
        UserActionContext context, CancellationToken cancellationToken = default);
}