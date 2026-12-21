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

    public Task<UserUnlockResult> UnlockUserAsync(
        UserId userId,
        CancellationToken cancellationToken = default) =>
        UserUnlockWorkflow.UnlockAsync(_store, _audit, userId, cancellationToken);
}