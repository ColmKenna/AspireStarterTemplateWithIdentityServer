using System.Data;
using System.Data.Common;
using System.Security.Claims;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Data.Adapters;
using IdentityServerProject.Security;
using IdentityServerProject.Services;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Users;

/// <summary>
///     Focused adapter tests for <see cref="EfIdentityUserAdministrationStore" /> covering paths that
///     need a mocked <see cref="UserManager{TUser}" /> rather than end-to-end DI resolution - namely,
///     mid-sequence Identity failures, transaction rollbacks on <see cref="IdentityResult.Failed" />,
///     and self-action guards across user mutation workflows. The rest of the port's behavior is
///     exercised indirectly through <see cref="UserListServiceTests" />,
///     <see cref="UserCreateServiceTests" />, and <see cref="UserDetailsServiceTests" /> via the real
///     (SQLite in-memory) DI container.
/// </summary>
public class EfIdentityUserAdministrationStoreTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public EfIdentityUserAdministrationStoreTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private static ApplicationUser MakeUser(string tag, string suffix) => new()
    {
        Id = $"{tag}-user-{suffix}",
        UserName = $"{tag}-username-{suffix}",
        Email = $"{tag}-email-{suffix}@sales.local",
        FullName = $"{tag} User {suffix}",
        LockoutEnabled = true
    };

    [Fact]
    public async Task UnlockUserAsync_SetLockoutFailure_ReturnsIdentityErrorsWithoutResettingAccessFailures()
    {
        ApplicationUser user = MakeUser(Guid.NewGuid().ToString("N"), "lockout-failure");
        Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
        userManager.Setup(manager => manager.FindByIdAsync(user.Id)).ReturnsAsync(user);
        userManager
            .Setup(manager => manager.SetLockoutEndDateAsync(user, null))
            .ReturnsAsync(IdentityResult.Failed(new IdentityError { Description = "Lockout state update failed." }));

        await _factory.RunInScopeAsync(async sp =>
        {
            var store = new EfIdentityUserAdministrationStore(
                sp.GetRequiredService<ApplicationDbContext>(),
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            UserUnlockOutcome outcome = await store.UnlockUserAsync(UserId.Create(user.Id));

            Assert.Equal(UserUnlockStatus.Failed, outcome.Result.Status);
            Assert.Equal("Lockout state update failed.", Assert.Single(outcome.Result.Errors));
            Assert.Equal(user.UserName, outcome.TargetName);
            userManager.Verify(manager => manager.ResetAccessFailedCountAsync(It.IsAny<ApplicationUser>()),
                Times.Never);
        });
    }

    [Fact]
    public async Task UnlockUserAsync_ResetAccessFailuresFailure_ReturnsIdentityErrors()
    {
        ApplicationUser user = MakeUser(Guid.NewGuid().ToString("N"), "reset-failure");
        Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
        userManager.Setup(manager => manager.FindByIdAsync(user.Id)).ReturnsAsync(user);
        userManager
            .Setup(manager => manager.SetLockoutEndDateAsync(user, null))
            .ReturnsAsync(IdentityResult.Success);
        userManager
            .Setup(manager => manager.ResetAccessFailedCountAsync(user))
            .ReturnsAsync(IdentityResult.Failed(new IdentityError { Description = "Access-failure reset failed." }));

        await _factory.RunInScopeAsync(async sp =>
        {
            var store = new EfIdentityUserAdministrationStore(
                sp.GetRequiredService<ApplicationDbContext>(),
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            UserUnlockOutcome outcome = await store.UnlockUserAsync(UserId.Create(user.Id));

            Assert.Equal(UserUnlockStatus.Failed, outcome.Result.Status);
            Assert.Equal("Access-failure reset failed.", Assert.Single(outcome.Result.Errors));
        });
    }

    [Fact]
    public async Task UnlockUserAsync_UserNotFound_ReturnsNotFoundWithRawIdAsTargetName()
    {
        Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
        userManager.Setup(manager => manager.FindByIdAsync("missing-user")).ReturnsAsync((ApplicationUser?)null);

        await _factory.RunInScopeAsync(async sp =>
        {
            var store = new EfIdentityUserAdministrationStore(
                sp.GetRequiredService<ApplicationDbContext>(),
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            UserUnlockOutcome outcome = await store.UnlockUserAsync(UserId.Create("missing-user"));

            Assert.Equal(UserUnlockStatus.NotFound, outcome.Result.Status);
            Assert.Equal("missing-user", outcome.TargetName);
        });
    }

    [Fact]
    public async Task LockoutEvaluation_UsesInjectedTimeProviderForGetUsersAndFindUserDetails()
    {
        string tag = Guid.NewGuid().ToString("N");
        var start = new DateTimeOffset(2026, 10, 15, 14, 0, 0, TimeSpan.Zero);
        DateTimeOffset lockoutEnd = start.AddMinutes(10);
        var fakeTime = new FakeTimeProvider(start);

        ApplicationUser user = MakeUser(tag, "lockout-boundary");
        user.LockoutEnd = lockoutEnd;

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            IdentityResult createResult = await userManager.CreateAsync(user, "P@ssw0rd123456!");
            Assert.True(createResult.Succeeded);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            var store = new EfIdentityUserAdministrationStore(
                sp.GetRequiredService<ApplicationDbContext>(),
                sp.GetRequiredService<UserManager<ApplicationUser>>(),
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                fakeTime);

            // Before lockoutEnd: locked out
            ListResult<UserListItem> listBefore =
                await store.GetUsersAsync(new ListQuery(user.UserName, Pagination.From(1, 10)));
            UserListItem listedBefore = Assert.Single(listBefore.Items);
            Assert.True(listedBefore.IsLockedOut);
            Assert.Equal(lockoutEnd, listedBefore.LockoutEnd);

            UserAccountDetails? detailsBefore = await store.FindUserDetailsAsync(UserId.Create(user.Id));
            Assert.NotNull(detailsBefore);
            Assert.True(detailsBefore!.IsLockedOut);

            // Advance to exact lockoutEnd boundary: no longer locked out (strict > comparison)
            fakeTime.Advance(TimeSpan.FromMinutes(10));

            ListResult<UserListItem> listAtBoundary =
                await store.GetUsersAsync(new ListQuery(user.UserName, Pagination.From(1, 10)));
            UserListItem listedAtBoundary = Assert.Single(listAtBoundary.Items);
            Assert.False(listedAtBoundary.IsLockedOut);

            UserAccountDetails? detailsAtBoundary = await store.FindUserDetailsAsync(UserId.Create(user.Id));
            Assert.NotNull(detailsAtBoundary);
            Assert.False(detailsAtBoundary!.IsLockedOut);
        });
    }

    [Fact]
    public async Task AddRoleAsync_SecurityStampFailure_RollsBackTransactionAndFormatsErrors()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "add-role-stamp-fail");
        string roleName = $"Role-{tag}";
        string sentinelRoleId = $"sentinel-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            var role = new IdentityRole(roleName);
            await roleManager.CreateAsync(role);
            dbContext.Users.Add(user);
            await dbContext.SaveChangesAsync();

            Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
            userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
            userManager.Setup(m => m.UpdateSecurityStampAsync(user)).Returns(async () =>
            {
                await StageSentinelRoleAsync(dbContext, sentinelRoleId);
                return IdentityResult.Failed(
                    new IdentityError { Description = "Security stamp update failed." },
                    new IdentityError { Description = "Constraint violated." });
            });

            var store = new EfIdentityUserAdministrationStore(
                dbContext, userManager.Object, roleManager, sp.GetRequiredService<TimeProvider>());
            RoleAdditionOutcome outcome = await store.AddRoleAsync(UserId.Create(user.Id), roleName);

            Assert.Equal(RoleAdditionStatus.ValidationFailed, outcome.Status);
            Assert.Equal(user.UserName, outcome.TargetName);
            Assert.Equal("Security stamp update failed. Constraint violated.", outcome.ErrorMessage);
            Assert.Null(dbContext.Database.CurrentTransaction);
            Assert.False(await dbContext.Roles.AsNoTracking().AnyAsync(r => r.Id == sentinelRoleId));
            Assert.False(await dbContext.UserRoles.AsNoTracking()
                .AnyAsync(ur => ur.UserId == user.Id && ur.RoleId == role.Id));
        });
    }

    [Fact]
    public async Task AddClaimAsync_AddClaimFailure_RollsBackTransactionAndFormatsErrors()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "add-claim-fail");
        string sentinelRoleId = $"sentinel-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
            userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
            userManager.Setup(m => m.AddClaimAsync(user, It.IsAny<Claim>())).Returns(async () =>
            {
                await StageSentinelRoleAsync(dbContext, sentinelRoleId);
                return IdentityResult.Failed(
                    new IdentityError { Description = "Claim rejected." },
                    new IdentityError { Description = "Invalid value." });
            });

            var store = new EfIdentityUserAdministrationStore(
                dbContext,
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            ClaimMutationOutcome outcome =
                await store.AddClaimAsync(UserId.Create(user.Id), new UserClaim("department", "sales"));

            Assert.Equal(ClaimMutationStatus.ValidationFailed, outcome.Status);
            Assert.Equal(user.UserName, outcome.TargetName);
            Assert.Equal("Claim rejected. Invalid value.", outcome.ErrorMessage);
            Assert.Null(dbContext.Database.CurrentTransaction);
            Assert.False(await dbContext.Roles.AsNoTracking().AnyAsync(r => r.Id == sentinelRoleId));
            userManager.Verify(m => m.UpdateSecurityStampAsync(It.IsAny<ApplicationUser>()), Times.Never);
        });
    }

    [Fact]
    public async Task RemoveClaimAsync_RemoveClaimFailure_RollsBackTransactionAndFormatsErrors()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "remove-claim-fail");
        string sentinelRoleId = $"sentinel-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
            userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
            userManager.Setup(m => m.RemoveClaimAsync(user, It.IsAny<Claim>())).Returns(async () =>
            {
                await StageSentinelRoleAsync(dbContext, sentinelRoleId);
                return IdentityResult.Failed(new IdentityError { Description = "Claim removal failed." });
            });

            var store = new EfIdentityUserAdministrationStore(
                dbContext,
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            ClaimMutationOutcome outcome =
                await store.RemoveClaimAsync(UserId.Create(user.Id), new UserClaim("department", "sales"));

            Assert.Equal(ClaimMutationStatus.ValidationFailed, outcome.Status);
            Assert.Equal(user.UserName, outcome.TargetName);
            Assert.Equal("Claim removal failed.", outcome.ErrorMessage);
            Assert.Null(dbContext.Database.CurrentTransaction);
            Assert.False(await dbContext.Roles.AsNoTracking().AnyAsync(r => r.Id == sentinelRoleId));
            userManager.Verify(m => m.UpdateSecurityStampAsync(It.IsAny<ApplicationUser>()), Times.Never);
        });
    }

    [Fact]
    public async Task ResetPasswordAsync_ResetFailure_RollsBackTransactionAndFormatsErrors()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "reset-pw-fail");
        string sentinelRoleId = $"sentinel-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
            userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
            userManager.Setup(m => m.GeneratePasswordResetTokenAsync(user)).ReturnsAsync("reset-token");
            userManager.Setup(m => m.ResetPasswordAsync(user, "reset-token", "Weak1!")).Returns(async () =>
            {
                await StageSentinelRoleAsync(dbContext, sentinelRoleId);
                return IdentityResult.Failed(
                    new IdentityError { Description = "Password too short." },
                    new IdentityError { Description = "Needs symbol." });
            });

            var store = new EfIdentityUserAdministrationStore(
                dbContext,
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            PasswordResetOutcome outcome = await store.ResetPasswordAsync(UserId.Create(user.Id), "Weak1!");

            Assert.Equal(PasswordResetStatus.ValidationFailed, outcome.Status);
            Assert.Equal(user.UserName, outcome.TargetName);
            Assert.Equal("Password too short. Needs symbol.", outcome.ErrorMessage);
            Assert.Null(dbContext.Database.CurrentTransaction);
            Assert.False(await dbContext.Roles.AsNoTracking().AnyAsync(r => r.Id == sentinelRoleId));
        });
    }

    [Fact]
    public async Task SuspendUserAsync_SetLockoutFailure_RollsBackTransactionAndReturnsValidationFailed()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "suspend-fail");
        string sentinelRoleId = $"sentinel-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
            userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
            userManager.Setup(m => m.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue)).Returns(async () =>
            {
                await StageSentinelRoleAsync(dbContext, sentinelRoleId);
                return IdentityResult.Failed(new IdentityError { Description = "Lockout update failed." });
            });

            var store = new EfIdentityUserAdministrationStore(
                dbContext,
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            UserSuspendOutcome outcome = await store.SuspendUserAsync(
                new UserActionContext(UserId.Create(user.Id), UserId.Create("other-admin")));

            Assert.Equal(UserSuspendStatus.ValidationFailed, outcome.Status);
            Assert.Equal(user.UserName, outcome.TargetName);
            Assert.Null(outcome.ErrorMessage);
            Assert.Null(dbContext.Database.CurrentTransaction);
            Assert.False(await dbContext.Roles.AsNoTracking().AnyAsync(r => r.Id == sentinelRoleId));
        });
    }

    [Fact]
    public async Task SuspendUserAsync_SelfAction_ReturnsSelfActionBlockedWithoutStartingMutation()
    {
        ApplicationUser user = MakeUser(Guid.NewGuid().ToString("N"), "suspend-self");
        Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
        userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            var store = new EfIdentityUserAdministrationStore(
                dbContext,
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            UserSuspendOutcome outcome = await store.SuspendUserAsync(
                new UserActionContext(UserId.Create(user.Id), UserId.Create(user.Id)));

            Assert.Equal(UserSuspendStatus.SelfActionBlocked, outcome.Status);
            Assert.Equal(user.UserName, outcome.TargetName);
            Assert.Null(dbContext.Database.CurrentTransaction);
            userManager.Verify(
                m => m.SetLockoutEndDateAsync(It.IsAny<ApplicationUser>(), It.IsAny<DateTimeOffset?>()),
                Times.Never);
        });
    }

    [Fact]
    public async Task DeleteUserAsync_DeleteFailure_RollsBackTransactionAndReturnsValidationFailed()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "delete-fail");
        string sentinelRoleId = $"sentinel-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
            userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
            userManager.Setup(m => m.DeleteAsync(user)).Returns(async () =>
            {
                await StageSentinelRoleAsync(dbContext, sentinelRoleId);
                return IdentityResult.Failed(new IdentityError { Description = "Delete failed." });
            });

            var store = new EfIdentityUserAdministrationStore(
                dbContext,
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            UserDeleteOutcome outcome = await store.DeleteUserAsync(
                new UserActionContext(UserId.Create(user.Id), UserId.Create("other-admin")));

            Assert.Equal(UserDeleteStatus.ValidationFailed, outcome.Status);
            Assert.Equal(user.UserName, outcome.TargetName);
            Assert.Null(outcome.ErrorMessage);
            Assert.Null(dbContext.Database.CurrentTransaction);
            Assert.False(await dbContext.Roles.AsNoTracking().AnyAsync(r => r.Id == sentinelRoleId));
        });
    }

    [Fact]
    public async Task DeleteUserAsync_SelfAction_ReturnsSelfActionBlockedWithoutStartingMutation()
    {
        ApplicationUser user = MakeUser(Guid.NewGuid().ToString("N"), "delete-self");
        Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
        userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            var store = new EfIdentityUserAdministrationStore(
                dbContext,
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            UserDeleteOutcome outcome = await store.DeleteUserAsync(
                new UserActionContext(UserId.Create(user.Id), UserId.Create(user.Id)));

            Assert.Equal(UserDeleteStatus.SelfActionBlocked, outcome.Status);
            Assert.Equal(user.UserName, outcome.TargetName);
            Assert.Null(dbContext.Database.CurrentTransaction);
            userManager.Verify(m => m.DeleteAsync(It.IsAny<ApplicationUser>()), Times.Never);
        });
    }

    [Fact]
    public async Task RotateSecurityStampAsync_SelfAction_ReturnsSelfActionBlockedWithoutUpdatingSecurityStamp()
    {
        ApplicationUser user = MakeUser(Guid.NewGuid().ToString("N"), "rotate-self");
        Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
        userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            var store = new EfIdentityUserAdministrationStore(
                dbContext,
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            SecurityStampRotationOutcome outcome = await store.RotateSecurityStampAsync(
                new UserActionContext(UserId.Create(user.Id), UserId.Create(user.Id)));

            Assert.Equal(SecurityStampRotationStatus.SelfActionBlocked, outcome.Status);
            Assert.Equal(user.UserName, outcome.TargetName);
            Assert.Null(dbContext.Database.CurrentTransaction);
            userManager.Verify(m => m.UpdateSecurityStampAsync(It.IsAny<ApplicationUser>()), Times.Never);
        });
    }

    [Fact]
    public async Task RotateSecurityStampAsync_UpdateFailure_ThrowsInvalidOperationExceptionAndRollsBackTransaction()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "rotate-fail");
        string sentinelRoleId = $"sentinel-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
            userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
            userManager.Setup(m => m.UpdateSecurityStampAsync(user)).Returns(async () =>
            {
                await StageSentinelRoleAsync(dbContext, sentinelRoleId);
                return IdentityResult.Failed(new IdentityError { Description = "Stamp rotation failed." });
            });

            var store = new EfIdentityUserAdministrationStore(
                dbContext,
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.RotateSecurityStampAsync(
                    new UserActionContext(UserId.Create(user.Id), UserId.Create("other-admin"))));

            Assert.Equal("The user's security stamp could not be updated.", ex.Message);
            Assert.Null(dbContext.Database.CurrentTransaction);
            Assert.False(await dbContext.Roles.AsNoTracking().AnyAsync(r => r.Id == sentinelRoleId));
        });
    }

    [Fact]
    public async Task RemoveRoleAsync_RemoveFromRoleFailure_RollsBackTransactionAndFormatsErrors()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "remove-role-fail");
        string roleName = $"Editor-{tag}";
        string sentinelRoleId = $"sentinel-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            var role = new IdentityRole(roleName);
            await roleManager.CreateAsync(role);
            dbContext.Users.Add(user);
            dbContext.UserRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = role.Id });
            await dbContext.SaveChangesAsync();

            Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
            userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
            userManager.Setup(m => m.RemoveFromRoleAsync(user, roleName)).Returns(async () =>
            {
                await StageSentinelRoleAsync(dbContext, sentinelRoleId);
                return IdentityResult.Failed(
                    new IdentityError { Description = "Role removal failed." },
                    new IdentityError { Description = "Store error." });
            });

            var store = new EfIdentityUserAdministrationStore(
                dbContext, userManager.Object, roleManager, sp.GetRequiredService<TimeProvider>());
            RoleRemovalOutcome outcome = await store.RemoveRoleAsync(
                UserId.Create(user.Id),
                roleName,
                "Administrator",
                UserId.Create("other-admin"));

            Assert.Equal(RoleRemovalStatus.ValidationFailed, outcome.Status);
            Assert.Equal(user.UserName, outcome.TargetName);
            Assert.False(outcome.RoleWasRemoved);
            Assert.Equal("Role removal failed. Store error.", outcome.ErrorMessage);
            Assert.Null(dbContext.Database.CurrentTransaction);
            Assert.False(await dbContext.Roles.AsNoTracking().AnyAsync(r => r.Id == sentinelRoleId));
        });
    }

    [Fact]
    public async Task RemoveRoleAsync_ProtectedRoleSelfAction_ReturnsSelfDemotionBlockedWithoutRemovingRole()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "remove-role-self");
        string protectedRoleName = $"ProtectedAdmin-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            var role = new IdentityRole(protectedRoleName);
            await roleManager.CreateAsync(role);
            dbContext.Users.Add(user);
            dbContext.UserRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = role.Id });
            await dbContext.SaveChangesAsync();

            Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
            userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);

            var store = new EfIdentityUserAdministrationStore(
                dbContext, userManager.Object, roleManager, sp.GetRequiredService<TimeProvider>());
            RoleRemovalOutcome outcome = await store.RemoveRoleAsync(
                UserId.Create(user.Id),
                protectedRoleName,
                protectedRoleName,
                UserId.Create(user.Id));

            Assert.Equal(RoleRemovalStatus.SelfDemotionBlocked, outcome.Status);
            Assert.Equal(user.UserName, outcome.TargetName);
            Assert.False(outcome.RoleWasRemoved);
            Assert.Null(outcome.ErrorMessage);
            Assert.Null(dbContext.Database.CurrentTransaction);
            userManager.Verify(
                m => m.RemoveFromRoleAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()),
                Times.Never);
        });
    }

    [Fact]
    public async Task StampMutatingOperations_EvictSecurityStampCacheOnlyAfterTransactionCommits()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "evict-after-commit");
        string roleName = $"EvictRole-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            var role = new IdentityRole(roleName);
            await roleManager.CreateAsync(role);
            dbContext.Users.Add(user);
            await dbContext.SaveChangesAsync();

            bool transactionActiveDuringInvalidation = false;
            var invalidator = new Mock<ISecurityStampCacheInvalidator>();
            invalidator
                .Setup(i => i.InvalidateUserAsync(user.Id, It.IsAny<CancellationToken>()))
                .Callback(() => transactionActiveDuringInvalidation = dbContext.Database.CurrentTransaction is not null)
                .Returns(Task.CompletedTask);

            Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
            userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
            userManager.Setup(m => m.UpdateSecurityStampAsync(user)).ReturnsAsync(IdentityResult.Success);

            var store = new EfIdentityUserAdministrationStore(
                dbContext,
                userManager.Object,
                roleManager,
                sp.GetRequiredService<TimeProvider>(),
                invalidator.Object);

            RoleAdditionOutcome outcome = await store.AddRoleAsync(UserId.Create(user.Id), roleName);

            Assert.Equal(RoleAdditionStatus.Added, outcome.Status);
            Assert.False(transactionActiveDuringInvalidation);
            Assert.True(await dbContext.UserRoles.AsNoTracking()
                .AnyAsync(ur => ur.UserId == user.Id && ur.RoleId == role.Id));
            invalidator.Verify(i => i.InvalidateUserAsync(user.Id, It.IsAny<CancellationToken>()), Times.Once);
        });
    }

    [Fact]
    public async Task RolledBackMutation_DoesNotEvictSecurityStampCache()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "rollback-no-evict");
        string roleName = $"RollbackRole-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            var role = new IdentityRole(roleName);
            await roleManager.CreateAsync(role);
            dbContext.Users.Add(user);
            await dbContext.SaveChangesAsync();

            var invalidator = new Mock<ISecurityStampCacheInvalidator>();
            Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
            userManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
            userManager
                .Setup(m => m.UpdateSecurityStampAsync(user))
                .ReturnsAsync(IdentityResult.Failed(new IdentityError { Description = "Stamp update failed." }));

            var store = new EfIdentityUserAdministrationStore(
                dbContext,
                userManager.Object,
                roleManager,
                sp.GetRequiredService<TimeProvider>(),
                invalidator.Object);

            RoleAdditionOutcome outcome = await store.AddRoleAsync(UserId.Create(user.Id), roleName);

            Assert.Equal(RoleAdditionStatus.ValidationFailed, outcome.Status);
            Assert.False(await dbContext.UserRoles.AsNoTracking()
                .AnyAsync(ur => ur.UserId == user.Id && ur.RoleId == role.Id));
            invalidator.Verify(
                i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never);
        });
    }

    [Fact]
    public async Task AddRoleAsync_RealIdentityManagers_QueriesRolesOnceAndPersistsInSingleWriteRoundTrip()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "add-role-sql");
        string roleName = $"Editor-{tag}";
        string? initialStamp = null;

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            Assert.True((await userManager.CreateAsync(user, "P@ssw0rd123456!")).Succeeded);
            Assert.True((await roleManager.CreateAsync(new IdentityRole(roleName))).Succeeded);
            initialStamp = user.SecurityStamp;
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            var recorder = new RoleOperationRecorder();
            await using ApplicationDbContext instrumentedDb = CreateInstrumentedDbContext(sp, recorder);
            (UserManager<ApplicationUser> userManager, RoleManager<IdentityRole> roleManager) =
                CreateRealManagers(sp, instrumentedDb);
            var store = new EfIdentityUserAdministrationStore(
                instrumentedDb, userManager, roleManager, sp.GetRequiredService<TimeProvider>());

            RoleAdditionOutcome outcome = await store.AddRoleAsync(UserId.Create(user.Id), roleName);

            Assert.Equal(RoleAdditionStatus.Added, outcome.Status);
            Assert.Equal(1, recorder.CountRoleSelects());
            Assert.Equal(1, recorder.SaveChangesCount);
            Assert.Single(recorder.Commands,
                sql => sql.Contains("INSERT INTO \"AspNetUserRoles\"", StringComparison.OrdinalIgnoreCase));
            Assert.Single(recorder.Commands,
                sql => sql.Contains("UPDATE \"AspNetUsers\"", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(2, recorder.WriteCommandCount);

            ApplicationUser? updated = await userManager.FindByIdAsync(user.Id);
            Assert.NotNull(updated);
            Assert.NotEqual(initialStamp, updated!.SecurityStamp);
            Assert.True(await userManager.IsInRoleAsync(updated, roleName));
        });
    }

    [Fact]
    public async Task AddRoleAsync_ConcurrentDuplicateInsert_ReturnsAlreadyMember()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "add-role-dup");
        string roleName = $"DuplicateRole-{tag}";
        string roleId = string.Empty;

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            var role = new IdentityRole(roleName);
            Assert.True((await userManager.CreateAsync(user, "P@ssw0rd123456!")).Succeeded);
            Assert.True((await roleManager.CreateAsync(role)).Succeeded);
            roleId = role.Id;
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            // Simulate a concurrent request committing the same (UserId, RoleId) row
            // after AddRoleAsync's membership check and right before its transaction starts.
            var raceInjector = new ConcurrentDuplicateRoleInsertInterceptor(user.Id, roleId);
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite(sp.GetRequiredService<SqliteConnection>())
                .AddInterceptors(raceInjector)
                .Options;
            await using var instrumentedDb = new ApplicationDbContext(options);
            (UserManager<ApplicationUser> userManager, RoleManager<IdentityRole> roleManager) =
                CreateRealManagers(sp, instrumentedDb);

            var store = new EfIdentityUserAdministrationStore(
                instrumentedDb, userManager, roleManager, sp.GetRequiredService<TimeProvider>());
            RoleAdditionOutcome outcome = await store.AddRoleAsync(UserId.Create(user.Id), roleName);

            Assert.Equal(RoleAdditionStatus.AlreadyMember, outcome.Status);
            Assert.Equal(user.UserName, outcome.TargetName);
            Assert.Null(instrumentedDb.Database.CurrentTransaction);
        });
    }

    [Fact]
    public async Task RemoveRoleAsync_NonProtectedRole_UsesReadCommittedIsolationAndSkipsTransactionOnEarlyReturns()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "remove-non-protected");
        string roleName = $"Reader-{tag}";
        string protectedRoleName = $"SysAdmin-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            Assert.True((await userManager.CreateAsync(user, "P@ssw0rd123456!")).Succeeded);
            Assert.True((await roleManager.CreateAsync(new IdentityRole(roleName))).Succeeded);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            var recorder = new RoleOperationRecorder();
            await using ApplicationDbContext instrumentedDb = CreateInstrumentedDbContext(sp, recorder);
            (UserManager<ApplicationUser> userManager, RoleManager<IdentityRole> roleManager) =
                CreateRealManagers(sp, instrumentedDb);
            var store = new EfIdentityUserAdministrationStore(
                instrumentedDb, userManager, roleManager, sp.GetRequiredService<TimeProvider>());

            // Early return: missing user opens no transaction.
            RoleRemovalOutcome missingUser = await store.RemoveRoleAsync(
                UserId.Create($"missing-{tag}"), roleName, protectedRoleName, null);
            Assert.Equal(RoleRemovalStatus.UserNotFound, missingUser.Status);
            Assert.Empty(recorder.TransactionIsolationLevels);

            // Early return: missing role opens no transaction.
            RoleRemovalOutcome missingRole = await store.RemoveRoleAsync(
                UserId.Create(user.Id), $"missing-role-{tag}", protectedRoleName, null);
            Assert.Equal(RoleRemovalStatus.RoleNotFound, missingRole.Status);
            Assert.Empty(recorder.TransactionIsolationLevels);

            // Early return: non-member on non-protected role opens no transaction.
            RoleRemovalOutcome notMember = await store.RemoveRoleAsync(
                UserId.Create(user.Id), roleName, protectedRoleName, null);
            Assert.Equal(RoleRemovalStatus.Succeeded, notMember.Status);
            Assert.False(notMember.RoleWasRemoved);
            Assert.Empty(recorder.TransactionIsolationLevels);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser loaded = (await userManager.FindByIdAsync(user.Id))!;
            Assert.True((await userManager.AddToRoleAsync(loaded, roleName)).Succeeded);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            var recorder = new RoleOperationRecorder();
            await using ApplicationDbContext instrumentedDb = CreateInstrumentedDbContext(sp, recorder);
            (UserManager<ApplicationUser> userManager, RoleManager<IdentityRole> roleManager) =
                CreateRealManagers(sp, instrumentedDb);
            var store = new EfIdentityUserAdministrationStore(
                instrumentedDb, userManager, roleManager, sp.GetRequiredService<TimeProvider>());

            RoleRemovalOutcome removed = await store.RemoveRoleAsync(
                UserId.Create(user.Id), roleName, protectedRoleName, null);

            Assert.Equal(RoleRemovalStatus.Succeeded, removed.Status);
            Assert.True(removed.RoleWasRemoved);
            Assert.Equal(IsolationLevel.ReadCommitted, Assert.Single(recorder.TransactionIsolationLevels));
            Assert.Equal(1, recorder.SaveChangesCount);
        });
    }

    [Fact]
    public async Task RemoveRoleAsync_ProtectedRole_UsesSerializableIsolationAndPreservesNonMemberOrdering()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser adminA = MakeUser(tag, "protected-a");
        ApplicationUser adminB = MakeUser(tag, "protected-b");
        ApplicationUser nonMember = MakeUser(tag, "protected-nonmember");
        string protectedRoleName = $"ProtectedRole-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            Assert.True((await roleManager.CreateAsync(new IdentityRole(protectedRoleName))).Succeeded);
            foreach (ApplicationUser u in new[] { adminA, adminB, nonMember })
                Assert.True((await userManager.CreateAsync(u, "P@ssw0rd123456!")).Succeeded);
            Assert.True((await userManager.AddToRoleAsync(adminA, protectedRoleName)).Succeeded);
            Assert.True((await userManager.AddToRoleAsync(adminB, protectedRoleName)).Succeeded);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            var recorder = new RoleOperationRecorder();
            await using ApplicationDbContext instrumentedDb = CreateInstrumentedDbContext(sp, recorder);
            (UserManager<ApplicationUser> userManager, RoleManager<IdentityRole> roleManager) =
                CreateRealManagers(sp, instrumentedDb);
            var store = new EfIdentityUserAdministrationStore(
                instrumentedDb, userManager, roleManager, sp.GetRequiredService<TimeProvider>());

            // Non-member removing protected role from themselves still returns Succeeded (RoleWasRemoved = false),
            // preserving membership-check-before-self-demotion ordering under Serializable isolation.
            RoleRemovalOutcome nonMemberOutcome = await store.RemoveRoleAsync(
                UserId.Create(nonMember.Id), protectedRoleName, protectedRoleName, UserId.Create(nonMember.Id));
            Assert.Equal(RoleRemovalStatus.Succeeded, nonMemberOutcome.Status);
            Assert.False(nonMemberOutcome.RoleWasRemoved);
            Assert.Equal(IsolationLevel.Serializable, Assert.Single(recorder.TransactionIsolationLevels));
            Assert.Equal(0, recorder.SaveChangesCount);

            recorder.Reset();

            // Removing protected role from one of two admins uses Serializable isolation and saves once.
            RoleRemovalOutcome removedOutcome = await store.RemoveRoleAsync(
                UserId.Create(adminA.Id), protectedRoleName, protectedRoleName, UserId.Create(adminB.Id));
            Assert.Equal(RoleRemovalStatus.Succeeded, removedOutcome.Status);
            Assert.True(removedOutcome.RoleWasRemoved);
            Assert.Equal(IsolationLevel.Serializable, Assert.Single(recorder.TransactionIsolationLevels));
            Assert.Equal(1, recorder.SaveChangesCount);
        });
    }

    private static ApplicationDbContext CreateInstrumentedDbContext(
        IServiceProvider sp,
        RoleOperationRecorder recorder)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(sp.GetRequiredService<SqliteConnection>())
            .AddInterceptors(recorder.CommandInterceptor, recorder.TransactionInterceptor, recorder.SaveChangesInterceptor)
            .Options;
        return new ApplicationDbContext(options);
    }

    private static (UserManager<ApplicationUser> UserManager, RoleManager<IdentityRole> RoleManager) CreateRealManagers(
        IServiceProvider sp,
        ApplicationDbContext dbContext)
    {
        ILookupNormalizer normalizer = sp.GetRequiredService<ILookupNormalizer>();
        IdentityErrorDescriber describer = sp.GetRequiredService<IdentityErrorDescriber>();

        var userStore = new UserStore<ApplicationUser, IdentityRole, ApplicationDbContext>(dbContext, describer);
        var roleStore = new RoleStore<IdentityRole, ApplicationDbContext>(dbContext, describer);

        var userManager = new UserManager<ApplicationUser>(
            userStore,
            sp.GetRequiredService<IOptions<IdentityOptions>>(),
            sp.GetRequiredService<IPasswordHasher<ApplicationUser>>(),
            Array.Empty<IUserValidator<ApplicationUser>>(),
            Array.Empty<IPasswordValidator<ApplicationUser>>(),
            normalizer,
            describer,
            sp,
            sp.GetRequiredService<ILogger<UserManager<ApplicationUser>>>());

        var roleManager = new RoleManager<IdentityRole>(
            roleStore,
            Array.Empty<IRoleValidator<IdentityRole>>(),
            normalizer,
            describer,
            sp.GetRequiredService<ILogger<RoleManager<IdentityRole>>>());

        return (userManager, roleManager);
    }

    private sealed class RoleOperationRecorder
    {
        private readonly List<string> _commands = [];
        private readonly List<IsolationLevel> _transactionIsolationLevels = [];
        private int _saveChangesCount;
        private int _writeCommandCount;

        public IReadOnlyList<string> Commands => _commands;
        public IReadOnlyList<IsolationLevel> TransactionIsolationLevels => _transactionIsolationLevels;
        public int SaveChangesCount => _saveChangesCount;
        public int WriteCommandCount => _writeCommandCount;

        public DbCommandInterceptor CommandInterceptor { get; }
        public DbTransactionInterceptor TransactionInterceptor { get; }
        public SaveChangesInterceptor SaveChangesInterceptor { get; }

        public RoleOperationRecorder()
        {
            CommandInterceptor = new CommandCapture(this);
            TransactionInterceptor = new TransactionCapture(this);
            SaveChangesInterceptor = new SaveChangesCapture(this);
        }

        public int CountRoleSelects() =>
            _commands.Count(sql =>
                sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                sql.Contains("AspNetRoles", StringComparison.OrdinalIgnoreCase));

        public void Reset()
        {
            _commands.Clear();
            _transactionIsolationLevels.Clear();
            _saveChangesCount = 0;
            _writeCommandCount = 0;
        }

        private void RecordCommand(string sql)
        {
            _commands.Add(sql);
            if (IsWriteSql(sql)) _writeCommandCount++;
        }

        private static bool IsWriteSql(string sql) =>
            sql.Contains("INSERT ", StringComparison.OrdinalIgnoreCase) ||
            sql.Contains("UPDATE ", StringComparison.OrdinalIgnoreCase) ||
            sql.Contains("DELETE ", StringComparison.OrdinalIgnoreCase);

        private sealed class CommandCapture(RoleOperationRecorder owner) : DbCommandInterceptor
        {
            public override InterceptionResult<DbDataReader> ReaderExecuting(
                DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
            {
                owner.RecordCommand(command.CommandText);
                return result;
            }

            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
                DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
            {
                owner.RecordCommand(command.CommandText);
                return ValueTask.FromResult(result);
            }

            public override InterceptionResult<int> NonQueryExecuting(
                DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
            {
                owner.RecordCommand(command.CommandText);
                return result;
            }

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
                DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
            {
                owner.RecordCommand(command.CommandText);
                return ValueTask.FromResult(result);
            }
        }

        private sealed class TransactionCapture(RoleOperationRecorder owner) : DbTransactionInterceptor
        {
            public override InterceptionResult<DbTransaction> TransactionStarting(
                DbConnection connection, TransactionStartingEventData eventData,
                InterceptionResult<DbTransaction> result)
            {
                owner._transactionIsolationLevels.Add(eventData.IsolationLevel);
                return result;
            }

            public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
                DbConnection connection, TransactionStartingEventData eventData,
                InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
            {
                owner._transactionIsolationLevels.Add(eventData.IsolationLevel);
                return ValueTask.FromResult(result);
            }
        }

        private sealed class SaveChangesCapture(RoleOperationRecorder owner) : SaveChangesInterceptor
        {
            public override InterceptionResult<int> SavingChanges(
                DbContextEventData eventData, InterceptionResult<int> result)
            {
                owner._saveChangesCount++;
                return result;
            }

            public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
                DbContextEventData eventData, InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
            {
                owner._saveChangesCount++;
                return ValueTask.FromResult(result);
            }
        }
    }

    private sealed class ConcurrentDuplicateRoleInsertInterceptor(string userId, string roleId) : DbTransactionInterceptor
    {
        private bool _injected;

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection,
            TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default)
        {
            if (!_injected)
            {
                _injected = true;
                await using DbCommand cmd = connection.CreateCommand();
                cmd.CommandText = "INSERT INTO AspNetUserRoles (UserId, RoleId) VALUES ($userId, $roleId);";
                DbParameter userParam = cmd.CreateParameter();
                userParam.ParameterName = "$userId";
                userParam.Value = userId;
                cmd.Parameters.Add(userParam);
                DbParameter roleParam = cmd.CreateParameter();
                roleParam.ParameterName = "$roleId";
                roleParam.Value = roleId;
                cmd.Parameters.Add(roleParam);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            return result;
        }
    }

    [Fact]
    public async Task FindUserDetailsAsync_LoadsProjectedProfileRolesAndClaimsWithoutTracking()
    {
        string tag = Guid.NewGuid().ToString("N");
        string roleA = $"A-{tag}-role";
        string roleB = $"B-{tag}-role";
        ApplicationUser user = MakeUser(tag, "details-projection");

        await _factory.RunInScopeAsync(async sp =>
        {
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await roleManager.CreateAsync(new IdentityRole(roleB))).Succeeded);
            Assert.True((await roleManager.CreateAsync(new IdentityRole(roleA))).Succeeded);
            Assert.True((await userManager.CreateAsync(user, "P@ssw0rd123456!")).Succeeded);
            Assert.True((await userManager.AddToRoleAsync(user, roleB)).Succeeded);
            Assert.True((await userManager.AddToRoleAsync(user, roleA)).Succeeded);
            Assert.True((await userManager.AddClaimAsync(user, new Claim("dept", "Engineering"))).Succeeded);
            Assert.True((await userManager.AddClaimAsync(user, new Claim("region", "EMEA"))).Succeeded);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            IIdentityUserAdministrationStore store = sp.GetRequiredService<IIdentityUserAdministrationStore>();
            ConfigurationDbCommandCounter capture = _factory.IdentityCommands.BeginCapture();

            UserAccountDetails? details = await store.FindUserDetailsAsync(UserId.Create(user.Id));

            Assert.NotNull(details);
            Assert.Equal(UserId.Create(user.Id), details!.Id);
            Assert.Equal(user.UserName, details.UserName);
            Assert.Equal(user.Email, details.Email);
            Assert.Equal(user.FullName, details.FullName);
            Assert.Equal(new[] { roleA, roleB }, details.AssignedRoles);
            Assert.Contains(roleA, details.AllRoles);
            Assert.Contains(roleB, details.AllRoles);
            Assert.Equal(details.AllRoles.OrderBy(r => r).ToList(), details.AllRoles);
            Assert.Equal(2, details.Claims.Count);
            Assert.Contains(details.Claims, c => c.Type == "dept" && c.Value == "Engineering");
            Assert.Contains(details.Claims, c => c.Type == "region" && c.Value == "EMEA");
            Assert.Empty(dbContext.ChangeTracker.Entries<ApplicationUser>());
            Assert.True(capture.ReadCount <= 2,
                $"Expected at most 2 IdentityDb reads (profile+roles+claims and AllRoles), got {capture.ReadCount}.");
        });
    }

    [Fact]
    public async Task FindUserDetailsAsync_MissingUser_ReturnsNullAndSkipsAllRolesQuery()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityUserAdministrationStore store = sp.GetRequiredService<IIdentityUserAdministrationStore>();
            ConfigurationDbCommandCounter capture = _factory.IdentityCommands.BeginCapture();

            UserAccountDetails? details = await store.FindUserDetailsAsync(UserId.Create("missing-user-id-xyz"));

            Assert.Null(details);
            Assert.Equal(1, capture.ReadCount);
        });
    }

    [Fact]
    public async Task FindUserDisplaySummaryAsync_ReturnsProjectedSummaryOrNullWithoutTracking()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "display-summary");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await userManager.CreateAsync(user, "P@ssw0rd123456!")).Succeeded);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            IIdentityUserAdministrationStore store = sp.GetRequiredService<IIdentityUserAdministrationStore>();
            ConfigurationDbCommandCounter capture = _factory.IdentityCommands.BeginCapture();

            UserDisplaySummary? summary = await store.FindUserDisplaySummaryAsync(UserId.Create(user.Id));

            Assert.NotNull(summary);
            Assert.Equal(UserId.Create(user.Id), summary!.Id);
            Assert.Equal(user.UserName, summary.UserName);
            Assert.Equal(user.FullName, summary.FullName);
            Assert.Empty(dbContext.ChangeTracker.Entries<ApplicationUser>());
            Assert.Equal(1, capture.ReadCount);

            UserDisplaySummary? missing = await store.FindUserDisplaySummaryAsync(UserId.Create("missing-summary-id"));
            Assert.Null(missing);
        });
    }

    private static async Task StageSentinelRoleAsync(ApplicationDbContext dbContext, string sentinelRoleId)
    {
        dbContext.Roles.Add(new IdentityRole
        {
            Id = sentinelRoleId,
            Name = sentinelRoleId,
            NormalizedName = sentinelRoleId.ToUpperInvariant()
        });
        await dbContext.SaveChangesAsync();
    }

    private static Mock<UserManager<ApplicationUser>> CreateUserManager() => new(
        Mock.Of<IUserStore<ApplicationUser>>(),
        null!,
        null!,
        null!,
        null!,
        null!,
        null!,
        null!,
        null!);
}