using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.Users;

public sealed partial class UserDetailsService
{
    public async Task<UserDetailsModel?> GetUserDetailsAsync(UserActionContext context,
        CancellationToken cancellationToken = default)
    {
        UserId userId = context.Target;
        UserId? currentUserId = context.ActingUser;
        if (userId.IsEmpty)
            return null;

        Task<UserAccountDetails?> accountTask = _store.FindUserDetailsAsync(userId, cancellationToken);
        Task<int> persistedGrantCountTask = _persistedGrantDbContext.PersistedGrants
            .AsNoTracking()
            .CountAsync(g => g.SubjectId == userId.Value, cancellationToken);

        await Task.WhenAll(accountTask, persistedGrantCountTask);

        UserAccountDetails? account = await accountTask;
        if (account is null)
            return null;

        int persistedGrantCount = await persistedGrantCountTask;

        var claims = account.Claims
            .Select(c => new UserClaimSummary
            {
                Type = c.Type,
                Value = c.Value,
                IsReserved = _reservedClaimTypes.IsReserved(c.Type)
            })
            .OrderBy(c => c.Type).ThenBy(c => c.Value)
            .ToList();

        return new UserDetailsModel
        {
            Id = account.Id,
            UserName = account.UserName,
            Email = account.Email,
            FullName = account.FullName,
            IsLockedOut = account.IsLockedOut,
            LockoutEnd = account.LockoutEnd,
            TwoFactorEnabled = account.TwoFactorEnabled,
            AssignedRoles = account.AssignedRoles.ToList(),
            AllRoles = account.AllRoles.ToList(),
            Claims = claims,
            PersistedGrantCount = persistedGrantCount,
            IsCurrentUser = currentUserId is { IsEmpty: false } && currentUserId.Value == account.Id
        };
    }

    public Task<UserDisplaySummary?> GetUserDisplaySummaryAsync(UserId userId,
        CancellationToken cancellationToken = default)
    {
        if (userId.IsEmpty)
            return Task.FromResult<UserDisplaySummary?>(null);

        return _store.FindUserDisplaySummaryAsync(userId, cancellationToken);
    }
}