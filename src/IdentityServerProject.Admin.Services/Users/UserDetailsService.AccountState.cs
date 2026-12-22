using IdentityServerProject.Services.AuditLogs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IdentityServerProject.Services.Users;

public sealed partial class UserDetailsService
{
    public Task<PasswordResetResult> ResetPasswordAsync(UserId userId, string newPassword,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.ResetPassword,
            userId.Value,
            userId.Value,
            () => ResetPasswordCoreAsync(userId, newPassword, cancellationToken),
            cancellationToken);

    private async Task<PasswordResetResult> ResetPasswordCoreAsync(UserId userId, string newPassword,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(newPassword))
            return await _audit.AuditDeniedAsync(
                AuditAction.ResetPassword, AuditReasonCode.ValidationFailed, userId, userId,
                "Password is required.", PasswordResetResult.Failed("Password is required."), cancellationToken);

        PasswordResetOutcome outcome = await _store.ResetPasswordAsync(userId, newPassword, cancellationToken);
        switch (outcome.Status)
        {
            case PasswordResetStatus.UserNotFound:
                await _audit.AuditDeniedAsync(AuditAction.ResetPassword, AuditReasonCode.NotFound, userId, outcome.TargetName,
                    "User not found.", cancellationToken);
                return PasswordResetResult.Failed("User not found.");

            case PasswordResetStatus.ValidationFailed:
                await _audit.AuditDeniedAsync(AuditAction.ResetPassword, AuditReasonCode.ValidationFailed, userId,
                    outcome.TargetName,
                    outcome.ErrorMessage!, cancellationToken);
                return PasswordResetResult.Failed(outcome.ErrorMessage!);
        }

        await _audit.AuditSucceededAsync(
            AuditAction.ResetPassword, userId, outcome.TargetName,
            "Password was reset by administrator", cancellationToken);

        (_, List<string> clientIds) = await DeletePersistedGrantsAsync(userId, cancellationToken);

        // External I/O is deliberately outside both database transactions. A failed client
        // notification cannot roll back the committed password reset or grant deletion.
        string? warningMessage = await SendBackChannelLogoutNotificationsAsync(
            userId,
            outcome.TargetName,
            clientIds,
            "Password was reset and access was revoked locally, but one or more clients could not be notified.",
            cancellationToken);

        return PasswordResetResult.Succeeded(warningMessage);
    }

    public Task<TwoFactorResetResult> ResetTwoFactorAsync(UserActionContext context,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.ResetTwoFactor,
            context.Target.Value,
            context.Target.Value,
            () => ResetTwoFactorCoreAsync(context, cancellationToken),
            cancellationToken);

    private async Task<TwoFactorResetResult> ResetTwoFactorCoreAsync(UserActionContext context,
        CancellationToken cancellationToken)
    {
        UserId userId = context.Target;
        TwoFactorResetOutcome outcome = await _store.ResetTwoFactorAsync(context, cancellationToken);
        switch (outcome.Status)
        {
            case TwoFactorResetStatus.UserNotFound:
                return await _audit.AuditDeniedAsync(AuditAction.ResetTwoFactor, AuditReasonCode.NotFound, userId,
                    outcome.TargetName, "User not found.", TwoFactorResetResult.Failed("User not found."), cancellationToken);

            case TwoFactorResetStatus.SelfActionBlocked:
                const string message = "Turn off your own two-factor sign-in on your account page.";
                return await _audit.AuditDeniedAsync(AuditAction.ResetTwoFactor, AuditReasonCode.SelfAction, userId,
                    outcome.TargetName, message, TwoFactorResetResult.Failed(message), cancellationToken);

            case TwoFactorResetStatus.ValidationFailed:
                return await _audit.AuditDeniedAsync(AuditAction.ResetTwoFactor, AuditReasonCode.ValidationFailed, userId,
                    outcome.TargetName, outcome.ErrorMessage!, TwoFactorResetResult.Failed(outcome.ErrorMessage!), cancellationToken);
        }

        await _audit.AuditSucceededAsync(
            AuditAction.ResetTwoFactor, userId, outcome.TargetName,
            "Two-factor sign-in was turned off by administrator", cancellationToken);
        return TwoFactorResetResult.Succeeded();
    }

    public Task<UserSuspendResult> SuspendUserAsync(UserActionContext context,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.SuspendUser,
            context.Target.Value,
            context.Target.Value,
            () => SuspendUserCoreAsync(context, cancellationToken),
            cancellationToken);

    private async Task<UserSuspendResult> SuspendUserCoreAsync(UserActionContext context,
        CancellationToken cancellationToken)
    {
        UserId userId = context.Target;
        UserSuspendOutcome outcome = await _store.SuspendUserAsync(context, cancellationToken);
        switch (outcome.Status)
        {
            case UserSuspendStatus.UserNotFound:
                await _audit.AuditDeniedAsync(AuditAction.SuspendUser, AuditReasonCode.NotFound, userId, outcome.TargetName,
                    "User not found.", cancellationToken);
                return UserSuspendResult.Failed("User not found.");

            case UserSuspendStatus.SelfActionBlocked:
                await _audit.AuditDeniedAsync(AuditAction.SuspendUser, AuditReasonCode.SelfAction, userId, outcome.TargetName,
                    "Cannot suspend your own account.", cancellationToken);
                return UserSuspendResult.Failed("You cannot suspend your own account.");

            case UserSuspendStatus.ValidationFailed:
                await _audit.AuditDeniedAsync(AuditAction.SuspendUser, AuditReasonCode.ValidationFailed, userId,
                    outcome.TargetName,
                    "Failed to suspend user.", cancellationToken);
                return UserSuspendResult.Failed("Failed to suspend user.");
        }

        await _audit.AuditSucceededAsync(
            AuditAction.SuspendUser, userId, outcome.TargetName,
            "User suspended manually by administrator", cancellationToken);

        return UserSuspendResult.Succeeded();
    }

    public Task<UserUnlockResult> UnlockUserAsync(UserId userId, CancellationToken cancellationToken = default) =>
        UserUnlockWorkflow.UnlockAsync(_store, _audit, userId, cancellationToken);

    public Task<UserDeleteResult> DeleteUserAsync(UserActionContext context,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.DeleteUser,
            context.Target.Value,
            context.Target.Value,
            () => DeleteUserCoreAsync(context, cancellationToken),
            cancellationToken);

    private async Task<UserDeleteResult> DeleteUserCoreAsync(UserActionContext context,
        CancellationToken cancellationToken)
    {
        UserId userId = context.Target;
        UserDeleteOutcome outcome = await _store.DeleteUserAsync(context, cancellationToken);
        switch (outcome.Status)
        {
            case UserDeleteStatus.UserNotFound:
                await _audit.AuditDeniedAsync(AuditAction.DeleteUser, AuditReasonCode.NotFound, userId, outcome.TargetName,
                    "User not found.", cancellationToken);
                return UserDeleteResult.Failed("User not found.");

            case UserDeleteStatus.SelfActionBlocked:
                await _audit.AuditDeniedAsync(AuditAction.DeleteUser, AuditReasonCode.SelfAction, userId, outcome.TargetName,
                    "Cannot delete your own account.", cancellationToken);
                return UserDeleteResult.Failed("You cannot delete your own account.");

            case UserDeleteStatus.ValidationFailed:
                await _audit.AuditDeniedAsync(AuditAction.DeleteUser, AuditReasonCode.ValidationFailed, userId,
                    outcome.TargetName,
                    "Failed to delete user.", cancellationToken);
                return UserDeleteResult.Failed("Failed to delete user.");
        }

        // Delete grants for the user as well.
        try
        {
            await _persistedGrantDbContext.ExecuteInTransactionAsync(async (transaction, ct) =>
            {
                await _persistedGrantDbContext.PersistedGrants
                    .Where(g => g.SubjectId == userId)
                    .ExecuteDeleteAsync(ct);

                await transaction.CommitAsync(ct);
            }, cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.RemoveGrantsOnUserDelete, userId, outcome.TargetName, ex,
                cancellationToken);
        }

        await _audit.AuditSucceededAsync(
            AuditAction.DeleteUser, userId, outcome.TargetName,
            "User deleted manually by administrator", cancellationToken);

        return UserDeleteResult.Succeeded();
    }
}