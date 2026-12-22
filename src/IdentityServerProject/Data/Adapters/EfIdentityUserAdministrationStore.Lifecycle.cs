using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;

namespace IdentityServerProject.Data.Adapters;

public sealed partial class EfIdentityUserAdministrationStore
{
    public async Task<UserUnlockOutcome> UnlockUserAsync(
        UserId userId, CancellationToken cancellationToken = default)
    {
        string userIdValue = userId.Value ?? string.Empty;
        ApplicationUser? user = await _userManager.FindByIdAsync(userIdValue);
        if (user is null) return new UserUnlockOutcome(UserUnlockResult.NotFound, userIdValue);

        string targetName = user.UserName ?? user.Id;

        IdentityResult lockoutResult = await _userManager.SetLockoutEndDateAsync(user, null);
        if (!lockoutResult.Succeeded) return new UserUnlockOutcome(UserUnlockResult.Failed(lockoutResult), targetName);

        IdentityResult resetResult = await _userManager.ResetAccessFailedCountAsync(user);
        if (!resetResult.Succeeded) return new UserUnlockOutcome(UserUnlockResult.Failed(resetResult), targetName);

        return new UserUnlockOutcome(UserUnlockResult.Succeeded, targetName);
    }

    public async Task<UserCreateOutcome> CreateUserAsync(
        UserCreateInputModel input, CancellationToken cancellationToken = default)
    {
        string userName = input.UserName?.Trim() ?? string.Empty;
        string? fullName = string.IsNullOrWhiteSpace(input.FullName) ? null : input.FullName.Trim();
        var user = new ApplicationUser
        {
            UserName = userName,
            Email = input.Email.Trim(),
            FullName = fullName,
            NormalizedFullName = ApplicationUser.NormalizeFullName(fullName),
            EmailConfirmed = true
        };

        IdentityResult result = await _userManager.CreateAsync(user, input.Password);
        if (!result.Succeeded)
        {
            AuditReasonCode reasonCode =
                result.Errors.Any(e => e.Code.StartsWith("Duplicate", StringComparison.Ordinal))
                    ? AuditReasonCode.NameCollision
                    : AuditReasonCode.ValidationFailed;
            return new UserCreateOutcome(UserCreateResult.Failed(result.Errors.Select(e => e.Description).ToList()),
                reasonCode);
        }

        return new UserCreateOutcome(UserCreateResult.Succeeded(user.Id), AuditReasonCode.Succeeded);
    }

    public Task<SecurityStampRotationOutcome> RotateSecurityStampAsync(
        UserActionContext context, CancellationToken cancellationToken = default)
    {
        string userIdValue = context.Target.Value ?? string.Empty;
        string? actingUserIdValue = context.ActingUser?.Value;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new SecurityStampRotationOutcome(SecurityStampRotationStatus.UserNotFound, userIdValue),
            (user, targetName) =>
                IsSelfAction(actingUserIdValue, user.Id)
                    ? Task.FromResult(new SecurityStampRotationOutcome(
                        SecurityStampRotationStatus.SelfActionBlocked, targetName))
                    : ExecuteIdentityTransactionAsync(
                        () => _userManager.UpdateSecurityStampAsync(user),
                        () => new SecurityStampRotationOutcome(SecurityStampRotationStatus.Succeeded, targetName),
                        _ => throw new InvalidOperationException("The user's security stamp could not be updated."),
                        cancellationToken,
                        onCommitted: () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken)),
            cancellationToken);
    }

    public Task<PasswordResetOutcome> ResetPasswordAsync(
        UserId userId, string newPassword, CancellationToken cancellationToken = default)
    {
        string userIdValue = userId.Value ?? string.Empty;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new PasswordResetOutcome(PasswordResetStatus.UserNotFound, userIdValue, null),
            (user, targetName) => ExecuteIdentityTransactionAsync(
                async () =>
                {
                    string token = await _userManager.GeneratePasswordResetTokenAsync(user);
                    return await _userManager.ResetPasswordAsync(user, token, newPassword);
                },
                () => new PasswordResetOutcome(PasswordResetStatus.Succeeded, targetName, null),
                error => new PasswordResetOutcome(PasswordResetStatus.ValidationFailed, targetName, error),
                cancellationToken,
                onCommitted: () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken)),
            cancellationToken);
    }

    public Task<TwoFactorResetOutcome> ResetTwoFactorAsync(
        UserActionContext context, CancellationToken cancellationToken = default)
    {
        string userIdValue = context.Target.Value ?? string.Empty;
        string? actingUserIdValue = context.ActingUser?.Value;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new TwoFactorResetOutcome(TwoFactorResetStatus.UserNotFound, userIdValue),
            (user, targetName) =>
                IsSelfAction(actingUserIdValue, user.Id)
                    ? Task.FromResult(new TwoFactorResetOutcome(TwoFactorResetStatus.SelfActionBlocked, targetName))
                    : ExecuteIdentityTransactionAsync(
                        async () =>
                        {
                            IdentityResult disabled = await _userManager.SetTwoFactorEnabledAsync(user, false);
                            // A new key, so the lost device cannot be used if two-factor is turned on again.
                            return disabled.Succeeded ? await _userManager.ResetAuthenticatorKeyAsync(user) : disabled;
                        },
                        () => new TwoFactorResetOutcome(TwoFactorResetStatus.Succeeded, targetName),
                        error => new TwoFactorResetOutcome(TwoFactorResetStatus.ValidationFailed, targetName, error),
                        cancellationToken,
                        onCommitted: () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken)),
            cancellationToken);
    }

    public Task<UserSuspendOutcome> SuspendUserAsync(
        UserActionContext context, CancellationToken cancellationToken = default)
    {
        string userIdValue = context.Target.Value ?? string.Empty;
        string? actingUserIdValue = context.ActingUser?.Value;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new UserSuspendOutcome(UserSuspendStatus.UserNotFound, userIdValue),
            (user, targetName) =>
                IsSelfAction(actingUserIdValue, user.Id)
                    ? Task.FromResult(new UserSuspendOutcome(UserSuspendStatus.SelfActionBlocked, targetName))
                    : ExecuteIdentityTransactionAsync(
                        () => _userManager.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue),
                        () => new UserSuspendOutcome(UserSuspendStatus.Succeeded, targetName),
                        _ => new UserSuspendOutcome(UserSuspendStatus.ValidationFailed, targetName),
                        cancellationToken),
            cancellationToken);
    }

    public Task<UserDeleteOutcome> DeleteUserAsync(
        UserActionContext context, CancellationToken cancellationToken = default)
    {
        string userIdValue = context.Target.Value ?? string.Empty;
        string? actingUserIdValue = context.ActingUser?.Value;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new UserDeleteOutcome(UserDeleteStatus.UserNotFound, userIdValue),
            (user, targetName) =>
                IsSelfAction(actingUserIdValue, user.Id)
                    ? Task.FromResult(new UserDeleteOutcome(UserDeleteStatus.SelfActionBlocked, targetName))
                    : ExecuteIdentityTransactionAsync(
                        // Note: Since DeleteAsync doesn't always automatically persist everything depending on how
                        // UserManager is configured, ExecuteIdentityTransactionAsync ensures SaveChangesAsync is called.
                        () => _userManager.DeleteAsync(user),
                        () => new UserDeleteOutcome(UserDeleteStatus.Succeeded, targetName),
                        _ => new UserDeleteOutcome(UserDeleteStatus.ValidationFailed, targetName),
                        cancellationToken,
                        onCommitted: () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken)),
            cancellationToken);
    }
}
