using IdentityServerProject.Services.AuditLogs;

namespace IdentityServerProject.Services.Users;

internal static class UserUnlockWorkflow
{
    public static async Task<UserUnlockResult> UnlockAsync(
        IIdentityUserAdministrationStore store,
        IAuditWriter auditWriter,
        UserId userId,
        CancellationToken cancellationToken)
    {
        try
        {
            (UserUnlockResult result, string targetName) = await store.UnlockUserAsync(userId, cancellationToken);

            switch (result.Status)
            {
                case UserUnlockStatus.NotFound:
                    await auditWriter.WriteAsync(new AdminAuditEvent(
                        AuditCategory.User, AuditAction.Unlock, AuditOutcome.Denied, AuditReasonCode.NotFound,
                        userId.Value, targetName, Details: "User not found."), cancellationToken);
                    return result;

                case UserUnlockStatus.Failed:
                    await auditWriter.WriteAsync(new AdminAuditEvent(
                        AuditCategory.User, AuditAction.Unlock, AuditOutcome.Denied, AuditReasonCode.ValidationFailed,
                        userId.Value, targetName,
                        Details: string.Join(" ", result.Errors)), cancellationToken);
                    return result;
            }

            await auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.User, AuditAction.Unlock, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                userId.Value, targetName,
                Details: $"Unlocked user '{targetName}'"), cancellationToken);

            return result;
        }
        catch (Exception ex)
        {
            await auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.User, AuditAction.Unlock, AuditOutcome.Failed, AuditReasonCode.PersistenceFailure,
                userId.Value, userId.Value,
                Details: $"Unexpected error ({ex.GetType().Name})"), cancellationToken);
            throw;
        }
    }
}
