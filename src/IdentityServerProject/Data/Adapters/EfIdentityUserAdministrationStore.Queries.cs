using IdentityServerProject.Services;
using IdentityServerProject.Services.Users;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Data.Adapters;

public sealed partial class EfIdentityUserAdministrationStore
{
    public async Task<ListResult<UserListItem>> GetUsersAsync(
        ListQuery query,
        CancellationToken cancellationToken = default)
    {
        Pagination pagination = query.Pagination.Normalize();

        IQueryable<ApplicationUser> dbQuery = ApplyFilter(_dbContext.Users.AsNoTracking(), query.Filter);

        int totalCount = await dbQuery.CountAsync(cancellationToken);

        DateTimeOffset now = _timeProvider.GetUtcNow();

        List<UserListItem> items = await dbQuery
            .OrderBy(u => u.NormalizedUserName)
            .ThenBy(u => u.Id)
            .Skip(pagination.Skip)
            .Take(pagination.PageSize)
            .Select(u => new UserListItem
            {
                Id = UserId.Create(u.Id),
                UserName = u.UserName ?? u.Id,
                Email = u.Email,
                FullName = u.FullName,
                IsLockedOut = u.LockoutEnd.HasValue && u.LockoutEnd.Value > now,
                LockoutEnd = u.LockoutEnd
            })
            .ToListAsync(cancellationToken);

        return new ListResult<UserListItem>
        {
            Items = items,
            TotalCount = totalCount,
            PageNumber = pagination.PageNumber,
            PageSize = pagination.PageSize
        };
    }

    public async Task<UserAccountDetails?> FindUserDetailsAsync(UserId userId,
        CancellationToken cancellationToken = default)
    {
        string userIdValue = userId.Value ?? string.Empty;

        UserDetailsProjection? user = await FindUserDetailsProjectionAsync(userIdValue, cancellationToken);
        if (user is null) return null;

        List<string> allRoles = await GetAllRoleNamesAsync(cancellationToken);
        List<string> assignedRoles = user.AssignedRoles.Order().ToList();

        return new UserAccountDetails(
            UserId.Create(user.Id),
            user.UserName ?? user.Id,
            user.Email,
            user.FullName,
            user.LockoutEnd.HasValue && user.LockoutEnd.Value > _timeProvider.GetUtcNow(),
            user.LockoutEnd,
            user.TwoFactorEnabled,
            assignedRoles,
            allRoles,
            user.Claims);
    }

    public async Task<UserDisplaySummary?> FindUserDisplaySummaryAsync(UserId userId,
        CancellationToken cancellationToken = default)
    {
        string userIdValue = userId.Value ?? string.Empty;

        return await _dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userIdValue)
            .Select(u => new UserDisplaySummary(
                UserId.Create(u.Id),
                u.UserName ?? u.Id,
                u.FullName))
            .FirstOrDefaultAsync(cancellationToken);
    }

    private Task<UserDetailsProjection?> FindUserDetailsProjectionAsync(
        string userIdValue,
        CancellationToken cancellationToken) =>
        _dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userIdValue)
            .Select(u => new UserDetailsProjection
            {
                Id = u.Id,
                UserName = u.UserName,
                Email = u.Email,
                FullName = u.FullName,
                LockoutEnd = u.LockoutEnd,
                TwoFactorEnabled = u.TwoFactorEnabled,
                AssignedRoles = _dbContext.UserRoles
                    .Where(ur => ur.UserId == u.Id)
                    .Join(_dbContext.Roles, ur => ur.RoleId, r => r.Id, (_, r) => r.Name)
                    .Where(name => name != null)
                    .Select(name => name!)
                    .ToList(),
                Claims = _dbContext.UserClaims
                    .Where(c => c.UserId == u.Id && c.ClaimType != null && c.ClaimValue != null)
                    .Select(c => new UserClaim(c.ClaimType!, c.ClaimValue!))
                    .ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

    private Task<List<string>> GetAllRoleNamesAsync(CancellationToken cancellationToken) =>
        _dbContext.Roles
            .AsNoTracking()
            .Where(r => r.Name != null)
            .Select(r => r.Name!)
            .Order()
            .ToListAsync(cancellationToken);

    private static IQueryable<ApplicationUser> ApplyFilter(IQueryable<ApplicationUser> query, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return query.Where(u => u.NormalizedUserName != null);

        string? escaped = LikeExtensions.EscapeLikePattern(filter.Trim().ToUpperInvariant());
        string pattern = $"{escaped}%";

        return query.Where(u =>
            (u.NormalizedUserName != null && EF.Functions.Like(u.NormalizedUserName, pattern)) ||
            (u.NormalizedEmail != null && EF.Functions.Like(u.NormalizedEmail, pattern)) ||
            (u.NormalizedFullName != null && EF.Functions.Like(u.NormalizedFullName, pattern)));
    }

    private sealed class UserDetailsProjection
    {
        public required string Id { get; init; }
        public string? UserName { get; init; }
        public string? Email { get; init; }
        public string? FullName { get; init; }
        public DateTimeOffset? LockoutEnd { get; init; }
        public bool TwoFactorEnabled { get; init; }
        public required List<string> AssignedRoles { get; init; }
        public required List<UserClaim> Claims { get; init; }
    }
}
