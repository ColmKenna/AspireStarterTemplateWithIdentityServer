using IdentityServerProject.Services.AuditLogs;

namespace IdentityServerProject.Services.Users;

public sealed class UserListService(
    IIdentityUserAdministrationStore store,
    IAuditWriter auditWriter) : IUserListService
{
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.User);
    private readonly IIdentityUserAdministrationStore _store = store;

    public Task<ListResult<UserListItem>> GetUsersAsync(
        ListQuery query,
        CancellationToken cancellationToken = default) =>
        _store.GetUsersAsync(query, cancellationToken);

    public async Task<UserUnlockResult> UnlockUserAsync(
        UserId userId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            (UserUnlockResult result, string targetName) = await _store.UnlockUserAsync(userId, cancellationToken);

            switch (result.Status)
            {
                case UserUnlockStatus.NotFound:
                    return await _audit.AuditDeniedAsync(
                        AuditAction.Unlock, AuditReasonCode.NotFound, userId.Value, targetName,
                        "User not found.", result, cancellationToken);

                case UserUnlockStatus.Failed:
                    return await _audit.AuditDeniedAsync(
                        AuditAction.Unlock, AuditReasonCode.ValidationFailed, userId.Value, targetName,
                        string.Join(" ", result.Errors), result, cancellationToken);
            }

            await _audit.AuditSucceededAsync(
                AuditAction.Unlock, userId.Value, targetName,
                $"Unlocked user '{targetName}'", cancellationToken);

            return result;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.Unlock, userId.Value, userId.Value, ex, cancellationToken);
            throw;
        }
    }
}