using IdentityServerProject.Services.AuditLogs;

namespace IdentityServerProject.Services.Users;

internal static class UserUnlockWorkflow
{
    public static Task<UserUnlockResult> UnlockAsync(
        IIdentityUserAdministrationStore store,
        IAuditWriter auditWriter,
        UserId userId,
        CancellationToken cancellationToken) =>
        UnlockAsync(store, new CategoryAuditHelper(auditWriter, AuditCategory.User), userId, cancellationToken);

    public static async Task<UserUnlockResult> UnlockAsync(
        IIdentityUserAdministrationStore store,
        CategoryAuditHelper audit,
        UserId userId,
        CancellationToken cancellationToken)
    {
        try
        {
            (UserUnlockResult result, string targetName) = await store.UnlockUserAsync(userId, cancellationToken);

            switch (result.Status)
            {
                case UserUnlockStatus.NotFound:
                    return await audit.AuditDeniedAsync(
                        AuditAction.Unlock, AuditReasonCode.NotFound, userId.Value, targetName,
                        "User not found.", result, cancellationToken);

                case UserUnlockStatus.Failed:
                    return await audit.AuditDeniedAsync(
                        AuditAction.Unlock, AuditReasonCode.ValidationFailed, userId.Value, targetName,
                        string.Join(" ", result.Errors), result, cancellationToken);
            }

            await audit.AuditSucceededAsync(
                AuditAction.Unlock, userId.Value, targetName,
                $"Unlocked user '{targetName}'", cancellationToken);

            return result;
        }
        catch (Exception ex)
        {
            await audit.AuditFailedAsync(AuditAction.Unlock, userId.Value, userId.Value, ex, cancellationToken);
            throw;
        }
    }
}