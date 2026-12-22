using System.Data;
using IdentityServerProject.Security;
using IdentityServerProject.Services;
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
public sealed partial class EfIdentityUserAdministrationStore(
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

    private Task<bool> IsUserInRoleAsync(string userId, string roleId, CancellationToken cancellationToken) =>
        _dbContext.UserRoles.AsNoTracking().AnyAsync(
            ur => ur.UserId == userId && ur.RoleId == roleId,
            cancellationToken);

    private static bool IsSelfAction(string? actingUserId, string targetUserId) =>
        !string.IsNullOrWhiteSpace(actingUserId) &&
        string.Equals(actingUserId, targetUserId, StringComparison.Ordinal);

    private static string FormatIdentityErrors(IdentityResult result) =>
        string.Join(" ", result.Errors.Select(e => e.Description));
}
