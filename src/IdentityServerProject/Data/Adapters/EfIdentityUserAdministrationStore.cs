using System.Data;
using System.Security.Claims;
using IdentityServerProject.Security;
using IdentityServerProject.Services;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IdentityServerProject.Data.Adapters;

/// <summary>
///     EF/ASP.NET Core Identity-backed <see cref="IIdentityUserAdministrationStore" /> adapter. Owns
///     every direct dependency on <see cref="ApplicationUser" />/<see cref="ApplicationDbContext" />,
///     including the transactional protected-admin invariants (self-demotion and last-administrator
///     protection) that must be evaluated atomically alongside the role-membership check they guard.
/// </summary>
public sealed class EfIdentityUserAdministrationStore(
    ApplicationDbContext dbContext,
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole> roleManager,
    TimeProvider timeProvider,
    ISecurityStampCacheInvalidator? securityStampCacheInvalidator = null) : IIdentityUserAdministrationStore
{
    private readonly ApplicationDbContext _dbContext = dbContext;
    private readonly RoleManager<IdentityRole> _roleManager = roleManager;
    private readonly ISecurityStampCacheInvalidator _securityStampCacheInvalidator =
        securityStampCacheInvalidator ?? NoOpSecurityStampCacheInvalidator.Instance;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly UserManager<ApplicationUser> _userManager = userManager;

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

    public async Task<UserUnlockOutcome> UnlockUserAsync(
        UserId userId, CancellationToken cancellationToken = default)
    {
        string userIdValue = userId.Value ?? string.Empty;
        ApplicationUser? user = await _userManager.FindByIdAsync(userIdValue);
        if (user is null) return new UserUnlockOutcome(UserUnlockResult.NotFound, userIdValue);

        string targetName = user.UserName ?? user.Id;

        IdentityResult lockoutResult = await _userManager.SetLockoutEndDateAsync(user, null);
        if (!lockoutResult.Succeeded) return new UserUnlockOutcome(UserUnlockResult.Failed(lockoutResult), targetName);

        IdentityResult resetResult = await _userManager.ResetAccessFailedCountAsync(user);
        if (!resetResult.Succeeded) return new UserUnlockOutcome(UserUnlockResult.Failed(resetResult), targetName);

        return new UserUnlockOutcome(UserUnlockResult.Succeeded, targetName);
    }

    public async Task<UserCreateOutcome> CreateUserAsync(
        UserCreateInputModel input, CancellationToken cancellationToken = default)
    {
        string userName = input.UserName?.Trim() ?? string.Empty;
        string? fullName = string.IsNullOrWhiteSpace(input.FullName) ? null : input.FullName.Trim();
        var user = new ApplicationUser
        {
            UserName = userName,
            Email = input.Email.Trim(),
            FullName = fullName,
            NormalizedFullName = ApplicationUser.NormalizeFullName(fullName),
            EmailConfirmed = true
        };

        IdentityResult result = await _userManager.CreateAsync(user, input.Password);
        if (!result.Succeeded)
        {
            AuditReasonCode reasonCode =
                result.Errors.Any(e => e.Code.StartsWith("Duplicate", StringComparison.Ordinal))
                    ? AuditReasonCode.NameCollision
                    : AuditReasonCode.ValidationFailed;
            return new UserCreateOutcome(UserCreateResult.Failed(result.Errors.Select(e => e.Description).ToList()),
                reasonCode);
        }

        return new UserCreateOutcome(UserCreateResult.Succeeded(user.Id), AuditReasonCode.Succeeded);
    }

    public async Task<UserAccountDetails?> FindUserDetailsAsync(UserId userId,
        CancellationToken cancellationToken = default)
    {
        string userIdValue = userId.Value ?? string.Empty;

        var user = await _dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userIdValue)
            .Select(u => new
            {
                u.Id,
                u.UserName,
                u.Email,
                u.FullName,
                u.LockoutEnd,
                u.TwoFactorEnabled,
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

        if (user is null) return null;

        List<string> allRoles = await _dbContext.Roles
            .AsNoTracking()
            .Where(r => r.Name != null)
            .Select(r => r.Name!)
            .Order()
            .ToListAsync(cancellationToken);

        List<string> assignedRoles = user.AssignedRoles
            .Order()
            .ToList();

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

    public Task<RoleAdditionOutcome> AddRoleAsync(UserId userId, string role,
        CancellationToken cancellationToken = default)
    {
        string userIdValue = userId.Value ?? string.Empty;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new RoleAdditionOutcome(RoleAdditionStatus.UserNotFound, userIdValue, null),
            async (user, targetName) =>
            {
                IdentityRole? roleEntity = await _roleManager.FindByNameAsync(role);
                if (roleEntity is null)
                    return new RoleAdditionOutcome(RoleAdditionStatus.RoleNotFound, targetName, null);

                bool isMember = await _dbContext.UserRoles.AnyAsync(
                    ur => ur.UserId == user.Id && ur.RoleId == roleEntity.Id, cancellationToken);
                if (isMember)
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
                    bool alreadyMember = await _dbContext.UserRoles.AsNoTracking().AnyAsync(
                        ur => ur.UserId == user.Id && ur.RoleId == roleEntity.Id, cancellationToken);
                    if (alreadyMember)
                        return new RoleAdditionOutcome(RoleAdditionStatus.AlreadyMember, targetName, null);

                    throw;
                }
            },
            cancellationToken);
    }

    public Task<RoleRemovalOutcome> RemoveRoleAsync(
        UserId userId,
        string role,
        string protectedRoleName,
        UserId? actingUserId,
        CancellationToken cancellationToken = default)
    {
        string userIdValue = userId.Value ?? string.Empty;
        string? actingUserIdValue = actingUserId?.Value;

        return _dbContext.ExecuteWithRetryAsync(async ct =>
        {
            ApplicationUser? user = await _userManager.FindByIdAsync(userIdValue);
            if (user is null)
                return new RoleRemovalOutcome(RoleRemovalStatus.UserNotFound, userIdValue, false, null);

            string targetName = user.UserName ?? user.Id;
            IdentityRole? roleEntity = await _roleManager.FindByNameAsync(role);
            if (roleEntity is null)
                return new RoleRemovalOutcome(RoleRemovalStatus.RoleNotFound, targetName, false, null);

            bool isProtectedRole = string.Equals(roleEntity.Name, protectedRoleName, StringComparison.OrdinalIgnoreCase);
            if (!isProtectedRole)
            {
                bool isMember = await _dbContext.UserRoles.AnyAsync(
                    ur => ur.UserId == user.Id && ur.RoleId == roleEntity.Id, ct);
                if (!isMember)
                    return new RoleRemovalOutcome(RoleRemovalStatus.Succeeded, targetName, false, null);
            }

            await using IDbContextTransaction transaction = await _dbContext.Database.BeginTransactionAsync(
                isProtectedRole ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted,
                ct);

            if (isProtectedRole)
            {
                bool isMember = await _dbContext.UserRoles.AnyAsync(
                    ur => ur.UserId == user.Id && ur.RoleId == roleEntity.Id, ct);
                if (!isMember)
                {
                    await transaction.RollbackAsync(ct);
                    return new RoleRemovalOutcome(RoleRemovalStatus.Succeeded, targetName, false, null);
                }

                RoleRemovalStatus? blockedStatus = await FindProtectedRoleRemovalBlockAsync(
                    user, roleEntity, protectedRoleName, actingUserIdValue, ct);
                if (blockedStatus is not null)
                {
                    await transaction.RollbackAsync(ct);
                    return new RoleRemovalOutcome(blockedStatus.Value, targetName, false, null);
                }
            }

            IdentityResult result = await _userManager.RemoveFromRoleAsync(user, roleEntity.Name!);
            if (!result.Succeeded)
            {
                await transaction.RollbackAsync(ct);
                _dbContext.ChangeTracker.Clear();
                return new RoleRemovalOutcome(RoleRemovalStatus.ValidationFailed, targetName, false,
                    FormatIdentityErrors(result));
            }

            if (_dbContext.ChangeTracker.HasChanges())
                await _dbContext.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            await _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, ct);
            return new RoleRemovalOutcome(RoleRemovalStatus.Succeeded, targetName, true, null);
        }, cancellationToken);
    }

    /// <summary>
    ///     Returns why removing <paramref name="role" /> from <paramref name="user" /> must be refused, or
    ///     <see langword="null" /> when it may proceed. Only the protected role is guarded: an administrator
    ///     cannot demote themselves, and the last member cannot be removed. Must run inside the caller's
    ///     serializable transaction so the member count cannot change before the removal commits.
    /// </summary>
    private async Task<RoleRemovalStatus?> FindProtectedRoleRemovalBlockAsync(
        ApplicationUser user,
        IdentityRole role,
        string protectedRoleName,
        string? actingUserId,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(role.Name, protectedRoleName, StringComparison.OrdinalIgnoreCase))
            return null;

        if (IsSelfAction(actingUserId, user.Id))
            return RoleRemovalStatus.SelfDemotionBlocked;

        int protectedMemberCount = await _dbContext.UserRoles
            .CountAsync(ur => ur.RoleId == role.Id, cancellationToken);
        return protectedMemberCount <= 1 ? RoleRemovalStatus.LastProtectedMemberBlocked : null;
    }

    public Task<ClaimMutationOutcome> AddClaimAsync(
        UserId userId, UserClaim claim, CancellationToken cancellationToken = default)
    {
        string claimType = claim.Type ?? string.Empty;
        string claimValue = claim.Value ?? string.Empty;
        string userIdValue = userId.Value ?? string.Empty;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new ClaimMutationOutcome(ClaimMutationStatus.UserNotFound, userIdValue, null),
            (user, targetName) => ExecuteIdentityTransactionAsync(
                async () =>
                {
                    IdentityResult result = await _userManager.AddClaimAsync(user, new Claim(claimType, claimValue));
                    return result.Succeeded ? await _userManager.UpdateSecurityStampAsync(user) : result;
                },
                () => new ClaimMutationOutcome(ClaimMutationStatus.Applied, targetName, null),
                error => new ClaimMutationOutcome(ClaimMutationStatus.ValidationFailed, targetName, error),
                cancellationToken,
                IsolationLevel.Serializable,
                async () =>
                {
                    bool alreadyExists = await _dbContext.UserClaims.AnyAsync(
                        existingClaim => existingClaim.UserId == userIdValue
                                         && existingClaim.ClaimType == claimType
                                         && existingClaim.ClaimValue == claimValue,
                        cancellationToken);
                    return alreadyExists
                        ? new ClaimMutationOutcome(ClaimMutationStatus.AlreadyExists, targetName, null)
                        : null;
                },
                onCommitted: () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken)),
            cancellationToken);
    }

    public Task<ClaimMutationOutcome> RemoveClaimAsync(
        UserId userId, UserClaim claim, CancellationToken cancellationToken = default)
    {
        string claimType = claim.Type ?? string.Empty;
        string claimValue = claim.Value ?? string.Empty;
        string userIdValue = userId.Value ?? string.Empty;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new ClaimMutationOutcome(ClaimMutationStatus.UserNotFound, userIdValue, null),
            (user, targetName) => ExecuteIdentityTransactionAsync(
                async () =>
                {
                    IdentityResult result =
                        await _userManager.RemoveClaimAsync(user, new Claim(claimType, claimValue));
                    return result.Succeeded ? await _userManager.UpdateSecurityStampAsync(user) : result;
                },
                () => new ClaimMutationOutcome(ClaimMutationStatus.Applied, targetName, null),
                error => new ClaimMutationOutcome(ClaimMutationStatus.ValidationFailed, targetName, error),
                cancellationToken,
                onCommitted: () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken)),
            cancellationToken);
    }

    public Task<SecurityStampRotationOutcome> RotateSecurityStampAsync(
        UserActionContext context, CancellationToken cancellationToken = default)
    {
        string userIdValue = context.Target.Value ?? string.Empty;
        string? actingUserIdValue = context.ActingUser?.Value;

        return _dbContext.ExecuteInTransactionAsync(async (transaction, ct) =>
        {
            ApplicationUser? user = await _userManager.FindByIdAsync(userIdValue);
            if (user is null)
            {
                await transaction.RollbackAsync(ct);
                return new SecurityStampRotationOutcome(SecurityStampRotationStatus.UserNotFound, userIdValue);
            }

            string targetName = user.UserName ?? user.Id;
            if (IsSelfAction(actingUserIdValue, user.Id))
            {
                await transaction.RollbackAsync(ct);
                return new SecurityStampRotationOutcome(SecurityStampRotationStatus.SelfActionBlocked, targetName);
            }

            IdentityResult stampResult = await _userManager.UpdateSecurityStampAsync(user);
            if (!stampResult.Succeeded)
                throw new InvalidOperationException("The user's security stamp could not be updated.");

            await transaction.CommitAsync(ct);
            await _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, ct);
            return new SecurityStampRotationOutcome(SecurityStampRotationStatus.Succeeded, targetName);
        }, cancellationToken: cancellationToken);
    }

    public Task<PasswordResetOutcome> ResetPasswordAsync(
        UserId userId, string newPassword, CancellationToken cancellationToken = default)
    {
        string userIdValue = userId.Value ?? string.Empty;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new PasswordResetOutcome(PasswordResetStatus.UserNotFound, userIdValue, null),
            (user, targetName) => ExecuteIdentityTransactionAsync(
                async () =>
                {
                    string token = await _userManager.GeneratePasswordResetTokenAsync(user);
                    return await _userManager.ResetPasswordAsync(user, token, newPassword);
                },
                () => new PasswordResetOutcome(PasswordResetStatus.Succeeded, targetName, null),
                error => new PasswordResetOutcome(PasswordResetStatus.ValidationFailed, targetName, error),
                cancellationToken,
                onCommitted: () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken)),
            cancellationToken);
    }

    public Task<TwoFactorResetOutcome> ResetTwoFactorAsync(
        UserActionContext context, CancellationToken cancellationToken = default)
    {
        string userIdValue = context.Target.Value ?? string.Empty;
        string? actingUserIdValue = context.ActingUser?.Value;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new TwoFactorResetOutcome(TwoFactorResetStatus.UserNotFound, userIdValue),
            (user, targetName) =>
                IsSelfAction(actingUserIdValue, user.Id)
                    ? Task.FromResult(new TwoFactorResetOutcome(TwoFactorResetStatus.SelfActionBlocked, targetName))
                    : ExecuteIdentityTransactionAsync(
                        async () =>
                        {
                            IdentityResult disabled = await _userManager.SetTwoFactorEnabledAsync(user, false);
                            // A new key, so the lost device cannot be used if two-factor is turned on again.
                            return disabled.Succeeded ? await _userManager.ResetAuthenticatorKeyAsync(user) : disabled;
                        },
                        () => new TwoFactorResetOutcome(TwoFactorResetStatus.Succeeded, targetName),
                        error => new TwoFactorResetOutcome(TwoFactorResetStatus.ValidationFailed, targetName, error),
                        cancellationToken,
                        onCommitted: () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken)),
            cancellationToken);
    }

    public Task<UserSuspendOutcome> SuspendUserAsync(
        UserActionContext context, CancellationToken cancellationToken = default)
    {
        string userIdValue = context.Target.Value ?? string.Empty;
        string? actingUserIdValue = context.ActingUser?.Value;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new UserSuspendOutcome(UserSuspendStatus.UserNotFound, userIdValue),
            (user, targetName) =>
                IsSelfAction(actingUserIdValue, user.Id)
                    ? Task.FromResult(new UserSuspendOutcome(UserSuspendStatus.SelfActionBlocked, targetName))
                    : ExecuteIdentityTransactionAsync(
                        () => _userManager.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue),
                        () => new UserSuspendOutcome(UserSuspendStatus.Succeeded, targetName),
                        _ => new UserSuspendOutcome(UserSuspendStatus.ValidationFailed, targetName),
                        cancellationToken),
            cancellationToken);
    }

    public Task<UserDeleteOutcome> DeleteUserAsync(
        UserActionContext context, CancellationToken cancellationToken = default)
    {
        string userIdValue = context.Target.Value ?? string.Empty;
        string? actingUserIdValue = context.ActingUser?.Value;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new UserDeleteOutcome(UserDeleteStatus.UserNotFound, userIdValue),
            (user, targetName) =>
                IsSelfAction(actingUserIdValue, user.Id)
                    ? Task.FromResult(new UserDeleteOutcome(UserDeleteStatus.SelfActionBlocked, targetName))
                    : ExecuteIdentityTransactionAsync(
                        // Note: Since DeleteAsync doesn't always automatically persist everything depending on how
                        // UserManager is configured, ExecuteIdentityTransactionAsync ensures SaveChangesAsync is called.
                        () => _userManager.DeleteAsync(user),
                        () => new UserDeleteOutcome(UserDeleteStatus.Succeeded, targetName),
                        _ => new UserDeleteOutcome(UserDeleteStatus.ValidationFailed, targetName),
                        cancellationToken,
                        onCommitted: () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken)),
            cancellationToken);
    }

    private Task<TOutcome> ExecuteWithUserAsync<TOutcome>(
        string userId,
        Func<TOutcome> notFoundOutcome,
        Func<ApplicationUser, string, Task<TOutcome>> action,
        CancellationToken cancellationToken) =>
        _dbContext.ExecuteWithRetryAsync(async _ =>
        {
            ApplicationUser? user = await _userManager.FindByIdAsync(userId);
            if (user is null) return notFoundOutcome();

            string targetName = user.UserName ?? user.Id;
            return await action(user, targetName);
        }, cancellationToken);

    private async Task<TOutcome> ExecuteIdentityTransactionAsync<TOutcome>(
        Func<Task<IdentityResult>> mutation,
        Func<TOutcome> onSuccess,
        Func<string, TOutcome> onFailure,
        CancellationToken cancellationToken,
        IsolationLevel? isolationLevel = null,
        Func<Task<TOutcome?>>? preCheck = null,
        Func<Task>? onCommitted = null) where TOutcome : class
    {
        await using IDbContextTransaction transaction = isolationLevel.HasValue
            ? await _dbContext.Database.BeginTransactionAsync(isolationLevel.Value, cancellationToken)
            : await _dbContext.Database.BeginTransactionAsync(cancellationToken);

        if (preCheck is not null)
        {
            TOutcome? earlyOutcome = await preCheck();
            if (earlyOutcome is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return earlyOutcome;
            }
        }

        IdentityResult result = await mutation();
        if (!result.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken);
            _dbContext.ChangeTracker.Clear();
            return onFailure(FormatIdentityErrors(result));
        }

        if (_dbContext.ChangeTracker.HasChanges())
            await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (onCommitted is not null)
            await onCommitted();
        return onSuccess();
    }

    private static bool IsSelfAction(string? actingUserId, string targetUserId) =>
        !string.IsNullOrWhiteSpace(actingUserId) &&
        string.Equals(actingUserId, targetUserId, StringComparison.Ordinal);

    private static string FormatIdentityErrors(IdentityResult result) =>
        string.Join(" ", result.Errors.Select(e => e.Description));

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
}