using System.Security.Cryptography;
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
    ISecurityStampCacheInvalidator? securityStampCacheInvalidator = null) : IRoleAdministrationStore
{
    private const int UserQueryBatchSize = 500;
    private readonly ApplicationDbContext _dbContext = dbContext;
    private readonly RoleManager<IdentityRole> _roleManager = roleManager;
    private readonly ISecurityStampCacheInvalidator _securityStampCacheInvalidator =
        securityStampCacheInvalidator ?? NoOpSecurityStampCacheInvalidator.Instance;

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
            IsProtected = r.Name == ProtectedAdminRoles.SysAdmin
        }).ToList();

        return new ListResult<RoleListItem>
        {
            Items = items,
            TotalCount = totalCount,
            PageNumber = pagination.PageNumber,
            PageSize = pagination.PageSize
        };
    }

    public Task<(RoleCreateOutcome Status, RoleId? RoleId, string? ErrorMessage)> CreateRoleAsync(
        RoleCreateInputModel input, CancellationToken cancellationToken = default) =>
        _dbContext.ExecuteWithRetryAsync<(RoleCreateOutcome Status, RoleId? RoleId, string? ErrorMessage)>(async ct =>
        {
            IdentityRole? existingRole = await _roleManager.FindByNameAsync(input.Name);
            if (existingRole is not null)
                return (RoleCreateOutcome.NameCollision, null, null);

            await using IDbContextTransaction transaction =
                await _dbContext.Database.BeginTransactionAsync(ct);

            var newRole = new IdentityRole(input.Name);
            IdentityResult result = await _roleManager.CreateAsync(newRole);

            if (!result.Succeeded)
            {
                await transaction.RollbackAsync(ct);
                string errorMessage = string.Join(" ", result.Errors.Select(e => e.Description));
                return (RoleCreateOutcome.ValidationFailed, null, errorMessage);
            }

            await _dbContext.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return (RoleCreateOutcome.Succeeded, RoleId.Create(newRole.Id), null);
        }, cancellationToken);

    public Task<(RoleDeleteOutcome Status, string TargetName, IReadOnlyList<UserId> AffectedUserIds)> DeleteRoleAsync(
        RoleId roleId, string protectedRoleName, CancellationToken cancellationToken = default)
    {
        string roleIdStr = roleId.Value ?? string.Empty;

        return _dbContext.ExecuteWithRetryAsync<(RoleDeleteOutcome Status, string TargetName, IReadOnlyList<UserId> AffectedUserIds)>(
            async ct =>
            {
                IdentityRole? role = await _roleManager.FindByIdAsync(roleIdStr);
                if (role is null)
                    return (RoleDeleteOutcome.RoleNotFound, roleIdStr, []);

                string targetName = role.Name ?? role.Id;
                if (string.Equals(role.Name, protectedRoleName, StringComparison.OrdinalIgnoreCase))
                    return (RoleDeleteOutcome.ProtectedRoleBlocked, targetName, []);

                await using IDbContextTransaction transaction =
                    await _dbContext.Database.BeginTransactionAsync(ct);

                List<string> affectedUserIdStrings = await _dbContext.UserRoles
                    .Where(ur => ur.RoleId == role.Id)
                    .Select(ur => ur.UserId)
                    .Distinct()
                    .ToListAsync(ct);

                IdentityResult result = await _roleManager.DeleteAsync(role);
                if (!result.Succeeded)
                {
                    await transaction.RollbackAsync(ct);
                    return (RoleDeleteOutcome.ValidationFailed, targetName, []);
                }

                await RotateAffectedUsersSecurityStampsAsync(affectedUserIdStrings, ct);
                await transaction.CommitAsync(ct);

                foreach (string affectedUserId in affectedUserIdStrings)
                    await _securityStampCacheInvalidator.InvalidateUserAsync(affectedUserId, ct);

                IReadOnlyList<UserId> affectedUserIds = affectedUserIdStrings.Select(UserId.Create).ToList();
                return (RoleDeleteOutcome.Succeeded, targetName, affectedUserIds);
            },
            cancellationToken);
    }

    private async Task RotateAffectedUsersSecurityStampsAsync(
        List<string> affectedUserIdStrings,
        CancellationToken cancellationToken)
    {
        foreach (string[] batch in affectedUserIdStrings.Chunk(UserQueryBatchSize))
        {
            // A fresh CSPRNG security stamp and concurrency stamp are generated per chunk so the
            // same pure-LINQ ExecuteUpdateAsync translates identically on SQL Server and SQLite
            // without provider-specific raw SQL. Every affected user's stamps rotate away from
            // their prior values, and SecurityStamp is never exposed outside encrypted cookies.
            string newSecurityStamp = GenerateSecurityStamp();
            string newConcurrencyStamp = Guid.NewGuid().ToString();

            await _dbContext.Users
                .Where(u => batch.Contains(u.Id))
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(u => u.SecurityStamp, newSecurityStamp)
                        .SetProperty(u => u.ConcurrencyStamp, newConcurrencyStamp),
                    cancellationToken);
        }
    }

    private static string GenerateSecurityStamp() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(20));

    private static IQueryable<IdentityRole> ApplyFilter(IQueryable<IdentityRole> query, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return query;

        string? escaped = LikeExtensions.EscapeLikePattern(filter.Trim().ToUpperInvariant());
        string pattern = $"{escaped}%";

        return query.Where(r => r.NormalizedName != null && EF.Functions.Like(r.NormalizedName, pattern));
    }
}
