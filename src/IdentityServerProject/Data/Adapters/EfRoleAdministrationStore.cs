using IdentityServerProject.Security;
using IdentityServerProject.Services;
using IdentityServerProject.Services.Roles;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IdentityServerProject.Data.Adapters;

public sealed class EfRoleAdministrationStore(
    ApplicationDbContext dbContext,
    RoleManager<IdentityRole> roleManager,
    UserManager<ApplicationUser> userManager,
    ISecurityStampCacheInvalidator? securityStampCacheInvalidator = null) : IRoleAdministrationStore
{
    private const int UserQueryBatchSize = 500;
    private readonly ApplicationDbContext _dbContext = dbContext;
    private readonly RoleManager<IdentityRole> _roleManager = roleManager;
    private readonly ISecurityStampCacheInvalidator _securityStampCacheInvalidator =
        securityStampCacheInvalidator ?? NoOpSecurityStampCacheInvalidator.Instance;
    private readonly UserManager<ApplicationUser> _userManager = userManager;

    public async Task<ListResult<RoleListItem>> GetRolesAsync(
        ListQuery query,
        CancellationToken cancellationToken = default)
    {
        Pagination pagination = query.Pagination.Normalize();

        IQueryable<IdentityRole> dbQuery = ApplyFilter(_dbContext.Roles.AsNoTracking(), query.Filter);

        int totalCount = await dbQuery.CountAsync(cancellationToken);

        var rows = await dbQuery
            .OrderBy(r => r.Name)
            .Skip(pagination.Skip)
            .Take(pagination.PageSize)
            .Select(r => new { r.Id, r.Name })
            .ToListAsync(cancellationToken);

        var items = rows.Select(r => new RoleListItem
        {
            Id = RoleId.Create(r.Id),
            Name = r.Name ?? string.Empty,
            IsProtected = r.Name == "SysAdmin"
        }).ToList();

        return new ListResult<RoleListItem>
        {
            Items = items,
            TotalCount = totalCount,
            PageNumber = pagination.PageNumber,
            PageSize = pagination.PageSize
        };
    }

    public async Task<RoleDetailsModel?> FindRoleAsync(RoleId roleId, CancellationToken cancellationToken = default)
    {
        string roleIdStr = roleId.Value ?? string.Empty;
        IdentityRole? role = await _dbContext.Roles.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == roleIdStr, cancellationToken);

        if (role is null) return null;

        return new RoleDetailsModel
        {
            Id = RoleId.Create(role.Id),
            Name = role.Name ?? string.Empty,
            IsProtected = role.Name == "SysAdmin"
        };
    }

    public async Task<(RoleCreateOutcome Status, RoleId? RoleId, string? ErrorMessage)> CreateRoleAsync(
        RoleCreateInputModel input, CancellationToken cancellationToken = default)
    {
        (RoleCreateOutcome Status, RoleId? RoleId, string? ErrorMessage) outcome = (
            Status: RoleCreateOutcome.NameCollision, RoleId: null, ErrorMessage: null);

        IExecutionStrategy strategy = _dbContext.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            _dbContext.ChangeTracker.Clear();

            IdentityRole? existingRole = await _roleManager.FindByNameAsync(input.Name);
            if (existingRole is not null)
            {
                outcome = (RoleCreateOutcome.NameCollision, null, null);
                return;
            }

            await using IDbContextTransaction transaction =
                await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            var newRole = new IdentityRole(input.Name);
            IdentityResult result = await _roleManager.CreateAsync(newRole);

            if (!result.Succeeded)
            {
                await transaction.RollbackAsync(cancellationToken);
                string errorMessage = string.Join(" ", result.Errors.Select(e => e.Description));
                outcome = (RoleCreateOutcome.ValidationFailed, null, errorMessage);
                return;
            }

            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            outcome = (RoleCreateOutcome.Succeeded, RoleId.Create(newRole.Id), null);
        });

        return outcome;
    }

    public async Task<(RoleDeleteOutcome Status, string TargetName, IReadOnlyList<UserId> AffectedUserIds)> DeleteRoleAsync(
        RoleId roleId, string protectedRoleName, CancellationToken cancellationToken = default)
    {
        string roleIdStr = roleId.Value ?? string.Empty;
        (RoleDeleteOutcome Status, string TargetName, IReadOnlyList<UserId> AffectedUserIds) outcome = (
            Status: RoleDeleteOutcome.RoleNotFound,
            TargetName: roleIdStr,
            AffectedUserIds: Array.Empty<UserId>());

        IExecutionStrategy strategy = _dbContext.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            _dbContext.ChangeTracker.Clear();
            outcome = (RoleDeleteOutcome.RoleNotFound, roleIdStr, Array.Empty<UserId>());

            IdentityRole? role = await _roleManager.FindByIdAsync(roleIdStr);
            if (role is null) return;

            string targetName = role.Name ?? role.Id;

            if (string.Equals(role.Name, protectedRoleName, StringComparison.OrdinalIgnoreCase))
            {
                outcome = (RoleDeleteOutcome.ProtectedRoleBlocked, targetName, Array.Empty<UserId>());
                return;
            }

            await using IDbContextTransaction transaction =
                await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            List<string> affectedUserIdStrings = await _dbContext.UserRoles
                .Where(ur => ur.RoleId == role.Id)
                .Select(ur => ur.UserId)
                .Distinct()
                .ToListAsync(cancellationToken);

            IdentityResult result = await _roleManager.DeleteAsync(role);
            if (!result.Succeeded)
            {
                await transaction.RollbackAsync(cancellationToken);
                outcome = (RoleDeleteOutcome.ValidationFailed, targetName, Array.Empty<UserId>());
                return;
            }

            foreach (string[] batch in affectedUserIdStrings.Chunk(UserQueryBatchSize))
            {
                List<ApplicationUser> affectedUsers = await _dbContext.Users
                    .Where(u => batch.Contains(u.Id))
                    .ToListAsync(cancellationToken);

                foreach (ApplicationUser user in affectedUsers)
                {
                    IdentityResult stampResult = await _userManager.UpdateSecurityStampAsync(user);
                    if (!stampResult.Succeeded)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        outcome = (RoleDeleteOutcome.ValidationFailed, targetName, Array.Empty<UserId>());
                        return;
                    }
                }
            }

            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            foreach (string affectedUserId in affectedUserIdStrings)
                await _securityStampCacheInvalidator.InvalidateUserAsync(affectedUserId, cancellationToken);

            IReadOnlyList<UserId> affectedUserIds = affectedUserIdStrings.Count == 0
                ? Array.Empty<UserId>()
                : affectedUserIdStrings.Select(UserId.Create).ToList();

            outcome = (RoleDeleteOutcome.Succeeded, targetName, affectedUserIds);
        });

        return outcome;
    }

    private static IQueryable<IdentityRole> ApplyFilter(IQueryable<IdentityRole> query, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return query;

        string? escaped = LikeExtensions.EscapeLikePattern(filter.Trim().ToUpperInvariant());
        string pattern = $"%{escaped}%";

        return query.Where(r => r.NormalizedName != null && EF.Functions.Like(r.NormalizedName, pattern));
    }
}