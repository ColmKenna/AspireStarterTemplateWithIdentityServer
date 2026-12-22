using System.Data;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Data.Adapters;

public sealed partial class EfIdentityUserAdministrationStore
{
    public Task<RoleAdditionOutcome> AddRoleAsync(UserId userId, string role,
        CancellationToken cancellationToken = default)
    {
        string userIdValue = userId.Value ?? string.Empty;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new RoleAdditionOutcome(RoleAdditionStatus.UserNotFound, userIdValue, null),
            (user, targetName) => AddRoleToUserAsync(user, targetName, role, cancellationToken),
            cancellationToken);
    }

    public Task<RoleRemovalOutcome> RemoveRoleAsync(
        UserId userId, string role, string protectedRoleName, UserId? actingUserId,
        CancellationToken cancellationToken = default)
    {
        string userIdValue = userId.Value ?? string.Empty;
        string? actingUserIdValue = actingUserId?.Value;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new RoleRemovalOutcome(RoleRemovalStatus.UserNotFound, userIdValue, false, null),
            async (user, targetName) =>
            {
                IdentityRole? roleEntity = await _roleManager.FindByNameAsync(role);
                if (roleEntity is null)
                    return new RoleRemovalOutcome(RoleRemovalStatus.RoleNotFound, targetName, false, null);

                IsolationLevel isolationLevel = IsolationLevel.Serializable;
                Func<Task<RoleRemovalOutcome?>>? preCheck = () =>
                    CheckProtectedRoleRemovalAsync(user, targetName, roleEntity, actingUserIdValue, cancellationToken);
                if (!string.Equals(roleEntity.Name, protectedRoleName, StringComparison.OrdinalIgnoreCase))
                {
                    if (!await IsUserInRoleAsync(user.Id, roleEntity.Id, cancellationToken))
                        return new RoleRemovalOutcome(RoleRemovalStatus.Succeeded, targetName, false, null);
                    isolationLevel = IsolationLevel.ReadCommitted;
                    preCheck = null;
                }

                return await ExecuteIdentityTransactionAsync(
                    () => _userManager.RemoveFromRoleAsync(user, roleEntity.Name!),
                    () => new RoleRemovalOutcome(RoleRemovalStatus.Succeeded, targetName, true, null),
                    error => new RoleRemovalOutcome(RoleRemovalStatus.ValidationFailed, targetName, false, error),
                    cancellationToken, isolationLevel, preCheck,
                    onCommitted: () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken));
            },
            cancellationToken);
    }

    private async Task<RoleAdditionOutcome> AddRoleToUserAsync(
        ApplicationUser user,
        string targetName,
        string role,
        CancellationToken cancellationToken)
    {
        IdentityRole? roleEntity = await _roleManager.FindByNameAsync(role);
        if (roleEntity is null)
            return new RoleAdditionOutcome(RoleAdditionStatus.RoleNotFound, targetName, null);

        if (await IsUserInRoleAsync(user.Id, roleEntity.Id, cancellationToken))
            return new RoleAdditionOutcome(RoleAdditionStatus.AlreadyMember, targetName, null);

        try
        {
            return await ExecuteIdentityTransactionAsync(
                () =>
                {
                    _dbContext.UserRoles.Add(new IdentityUserRole<string>
                    {
                        UserId = user.Id,
                        RoleId = roleEntity.Id
                    });
                    return _userManager.UpdateSecurityStampAsync(user);
                },
                () => new RoleAdditionOutcome(RoleAdditionStatus.Added, targetName, null),
                error => new RoleAdditionOutcome(RoleAdditionStatus.ValidationFailed, targetName, error),
                cancellationToken,
                onCommitted: () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken));
        }
        catch (DbUpdateException)
        {
            _dbContext.ChangeTracker.Clear();
            if (await IsUserInRoleAsync(user.Id, roleEntity.Id, cancellationToken))
                return new RoleAdditionOutcome(RoleAdditionStatus.AlreadyMember, targetName, null);

            throw;
        }
    }

    private async Task<RoleRemovalOutcome?> CheckProtectedRoleRemovalAsync(
        ApplicationUser user,
        string targetName,
        IdentityRole roleEntity,
        string? actingUserId,
        CancellationToken cancellationToken)
    {
        if (!await IsUserInRoleAsync(user.Id, roleEntity.Id, cancellationToken))
            return new RoleRemovalOutcome(RoleRemovalStatus.Succeeded, targetName, false, null);

        RoleRemovalStatus? blockedStatus =
            await FindProtectedRoleRemovalBlockAsync(user, roleEntity, actingUserId, cancellationToken);
        return blockedStatus is not null
            ? new RoleRemovalOutcome(blockedStatus.Value, targetName, false, null)
            : null;
    }

    /// <summary>
    ///     Returns why removing the protected <paramref name="role" /> from <paramref name="user" /> must be
    ///     refused, or <see langword="null" /> when it may proceed. An administrator cannot demote themselves,
    ///     and the last member cannot be removed. Must run inside the caller's serializable transaction so the
    ///     member count cannot change before the removal commits.
    /// </summary>
    private async Task<RoleRemovalStatus?> FindProtectedRoleRemovalBlockAsync(
        ApplicationUser user,
        IdentityRole role,
        string? actingUserId,
        CancellationToken cancellationToken)
    {
        if (IsSelfAction(actingUserId, user.Id))
            return RoleRemovalStatus.SelfDemotionBlocked;

        int protectedMemberCount = await _dbContext.UserRoles
            .CountAsync(ur => ur.RoleId == role.Id, cancellationToken);
        return protectedMemberCount <= 1 ? RoleRemovalStatus.LastProtectedMemberBlocked : null;
    }
}
