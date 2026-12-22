using System.Data;
using System.Data.Common;
using System.Security.Claims;
using IdentityServerProject.Data;
using IdentityServerProject.Data.Adapters;
using IdentityServerProject.Security;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Data;

public class EfIdentityUserAdministrationStoreTests
{
    [Fact]
    public async Task RemoveRoleAsync_ProtectedRole_UsesSerializableIsolationAndInvalidatesCacheAfterCommit()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        ApplicationUser target = await fixture.SeedUserAsync("target");
        ApplicationUser otherAdmin = await fixture.SeedUserAsync("other-admin");
        IdentityRole role = await fixture.SeedRoleAsync(ProtectedAdminRoles.SysAdmin);
        await fixture.SeedUserRoleAsync(target.Id, role.Id);
        await fixture.SeedUserRoleAsync(otherAdmin.Id, role.Id);
        fixture.TransactionRecorder.Clear();

        fixture.UserManager.Setup(m => m.FindByIdAsync(target.Id)).ReturnsAsync(target);
        fixture.RoleManager.Setup(m => m.FindByNameAsync(ProtectedAdminRoles.SysAdmin)).ReturnsAsync(role);
        fixture.UserManager.Setup(m => m.RemoveFromRoleAsync(target, ProtectedAdminRoles.SysAdmin))
            .ReturnsAsync(IdentityResult.Success);

        bool transactionActiveDuringInvalidation = false;
        fixture.CacheInvalidator
            .Setup(i => i.InvalidateUserAsync(target.Id, It.IsAny<CancellationToken>()))
            .Callback(() => transactionActiveDuringInvalidation = fixture.DbContext.Database.CurrentTransaction is not null)
            .Returns(Task.CompletedTask);

        RoleRemovalOutcome outcome = await fixture.Store.RemoveRoleAsync(
            UserId.Create(target.Id),
            ProtectedAdminRoles.SysAdmin,
            ProtectedAdminRoles.SysAdmin,
            UserId.Create(otherAdmin.Id));

        Assert.Equal(RoleRemovalStatus.Succeeded, outcome.Status);
        Assert.True(outcome.RoleWasRemoved);
        Assert.Equal(target.UserName, outcome.TargetName);
        Assert.Equal([IsolationLevel.Serializable], fixture.TransactionRecorder.IsolationLevels);
        Assert.False(transactionActiveDuringInvalidation);
        fixture.CacheInvalidator.Verify(i => i.InvalidateUserAsync(target.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RemoveRoleAsync_NonProtectedRole_UsesReadCommittedIsolationAndInvalidatesCacheAfterCommit()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        ApplicationUser target = await fixture.SeedUserAsync("target");
        IdentityRole role = await fixture.SeedRoleAsync("Editor");
        await fixture.SeedUserRoleAsync(target.Id, role.Id);
        fixture.TransactionRecorder.Clear();

        fixture.UserManager.Setup(m => m.FindByIdAsync(target.Id)).ReturnsAsync(target);
        fixture.RoleManager.Setup(m => m.FindByNameAsync("Editor")).ReturnsAsync(role);
        fixture.UserManager.Setup(m => m.RemoveFromRoleAsync(target, "Editor"))
            .ReturnsAsync(IdentityResult.Success);

        RoleRemovalOutcome outcome = await fixture.Store.RemoveRoleAsync(
            UserId.Create(target.Id),
            "Editor",
            ProtectedAdminRoles.SysAdmin,
            UserId.Create("actor"));

        Assert.Equal(RoleRemovalStatus.Succeeded, outcome.Status);
        Assert.True(outcome.RoleWasRemoved);
        Assert.Equal([IsolationLevel.ReadCommitted], fixture.TransactionRecorder.IsolationLevels);
        fixture.CacheInvalidator.Verify(i => i.InvalidateUserAsync(target.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RemoveRoleAsync_NonProtectedRoleNotMember_SkipsTransactionAndCacheInvalidation()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        ApplicationUser target = await fixture.SeedUserAsync("target");
        IdentityRole role = await fixture.SeedRoleAsync("Editor");
        fixture.TransactionRecorder.Clear();

        fixture.UserManager.Setup(m => m.FindByIdAsync(target.Id)).ReturnsAsync(target);
        fixture.RoleManager.Setup(m => m.FindByNameAsync("Editor")).ReturnsAsync(role);

        RoleRemovalOutcome outcome = await fixture.Store.RemoveRoleAsync(
            UserId.Create(target.Id),
            "Editor",
            ProtectedAdminRoles.SysAdmin,
            UserId.Create("actor"));

        Assert.Equal(RoleRemovalStatus.Succeeded, outcome.Status);
        Assert.False(outcome.RoleWasRemoved);
        Assert.Empty(fixture.TransactionRecorder.IsolationLevels);
        fixture.UserManager.Verify(m => m.RemoveFromRoleAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()), Times.Never);
        fixture.CacheInvalidator.Verify(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RemoveRoleAsync_ProtectedRoleSelfDemotion_BlocksAndRollsBackWithoutCacheInvalidation()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        ApplicationUser admin = await fixture.SeedUserAsync("admin");
        ApplicationUser otherAdmin = await fixture.SeedUserAsync("other-admin");
        IdentityRole role = await fixture.SeedRoleAsync(ProtectedAdminRoles.SysAdmin);
        await fixture.SeedUserRoleAsync(admin.Id, role.Id);
        await fixture.SeedUserRoleAsync(otherAdmin.Id, role.Id);
        fixture.TransactionRecorder.Clear();

        fixture.UserManager.Setup(m => m.FindByIdAsync(admin.Id)).ReturnsAsync(admin);
        fixture.RoleManager.Setup(m => m.FindByNameAsync(ProtectedAdminRoles.SysAdmin)).ReturnsAsync(role);

        RoleRemovalOutcome outcome = await fixture.Store.RemoveRoleAsync(
            UserId.Create(admin.Id),
            ProtectedAdminRoles.SysAdmin,
            ProtectedAdminRoles.SysAdmin,
            UserId.Create(admin.Id));

        Assert.Equal(RoleRemovalStatus.SelfDemotionBlocked, outcome.Status);
        Assert.False(outcome.RoleWasRemoved);
        Assert.Equal([IsolationLevel.Serializable], fixture.TransactionRecorder.IsolationLevels);
        Assert.Null(fixture.DbContext.Database.CurrentTransaction);
        fixture.UserManager.Verify(m => m.RemoveFromRoleAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()), Times.Never);
        fixture.CacheInvalidator.Verify(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RemoveRoleAsync_ProtectedRoleLastAdmin_BlocksAndRollsBackWithoutCacheInvalidation()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        ApplicationUser lastAdmin = await fixture.SeedUserAsync("last-admin");
        IdentityRole role = await fixture.SeedRoleAsync(ProtectedAdminRoles.SysAdmin);
        await fixture.SeedUserRoleAsync(lastAdmin.Id, role.Id);
        fixture.TransactionRecorder.Clear();

        fixture.UserManager.Setup(m => m.FindByIdAsync(lastAdmin.Id)).ReturnsAsync(lastAdmin);
        fixture.RoleManager.Setup(m => m.FindByNameAsync(ProtectedAdminRoles.SysAdmin)).ReturnsAsync(role);

        RoleRemovalOutcome outcome = await fixture.Store.RemoveRoleAsync(
            UserId.Create(lastAdmin.Id),
            ProtectedAdminRoles.SysAdmin,
            ProtectedAdminRoles.SysAdmin,
            UserId.Create("different-actor"));

        Assert.Equal(RoleRemovalStatus.LastProtectedMemberBlocked, outcome.Status);
        Assert.False(outcome.RoleWasRemoved);
        Assert.Equal([IsolationLevel.Serializable], fixture.TransactionRecorder.IsolationLevels);
        Assert.Null(fixture.DbContext.Database.CurrentTransaction);
        fixture.UserManager.Verify(m => m.RemoveFromRoleAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()), Times.Never);
        fixture.CacheInvalidator.Verify(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RemoveRoleAsync_RemoveFromRoleFailure_RollsBackClearsTrackerAndDoesNotInvalidateCache()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        ApplicationUser target = await fixture.SeedUserAsync("target");
        IdentityRole role = await fixture.SeedRoleAsync("Editor");
        await fixture.SeedUserRoleAsync(target.Id, role.Id);

        fixture.UserManager.Setup(m => m.FindByIdAsync(target.Id)).ReturnsAsync(target);
        fixture.RoleManager.Setup(m => m.FindByNameAsync("Editor")).ReturnsAsync(role);
        fixture.UserManager.Setup(m => m.RemoveFromRoleAsync(target, "Editor"))
            .Returns(async () =>
            {
                fixture.DbContext.Roles.Add(new IdentityRole { Id = "sentinel-role", Name = "Sentinel", NormalizedName = "SENTINEL" });
                await fixture.DbContext.SaveChangesAsync();
                return IdentityResult.Failed(
                    new IdentityError { Description = "First error." },
                    new IdentityError { Description = "Second error." });
            });

        RoleRemovalOutcome outcome = await fixture.Store.RemoveRoleAsync(
            UserId.Create(target.Id),
            "Editor",
            ProtectedAdminRoles.SysAdmin,
            UserId.Create("actor"));

        Assert.Equal(RoleRemovalStatus.ValidationFailed, outcome.Status);
        Assert.False(outcome.RoleWasRemoved);
        Assert.Equal("First error. Second error.", outcome.ErrorMessage);
        Assert.Null(fixture.DbContext.Database.CurrentTransaction);
        Assert.Empty(fixture.DbContext.ChangeTracker.Entries());
        Assert.False(await fixture.DbContext.Roles.AsNoTracking().AnyAsync(r => r.Id == "sentinel-role"));
        fixture.CacheInvalidator.Verify(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RotateSecurityStampAsync_MissingUser_ReturnsUserNotFound()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        fixture.UserManager.Setup(m => m.FindByIdAsync("missing-user")).ReturnsAsync((ApplicationUser?)null);

        SecurityStampRotationOutcome outcome = await fixture.Store.RotateSecurityStampAsync(
            new UserActionContext(UserId.Create("missing-user"), UserId.Create("actor")));

        Assert.Equal(SecurityStampRotationStatus.UserNotFound, outcome.Status);
        Assert.Equal("missing-user", outcome.TargetName);
        Assert.Null(fixture.DbContext.Database.CurrentTransaction);
        fixture.UserManager.Verify(m => m.UpdateSecurityStampAsync(It.IsAny<ApplicationUser>()), Times.Never);
        fixture.CacheInvalidator.Verify(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RotateSecurityStampAsync_SelfAction_ReturnsSelfActionBlocked()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        ApplicationUser user = await fixture.SeedUserAsync("self-user");
        fixture.UserManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);

        SecurityStampRotationOutcome outcome = await fixture.Store.RotateSecurityStampAsync(
            new UserActionContext(UserId.Create(user.Id), UserId.Create(user.Id)));

        Assert.Equal(SecurityStampRotationStatus.SelfActionBlocked, outcome.Status);
        Assert.Equal(user.UserName, outcome.TargetName);
        Assert.Null(fixture.DbContext.Database.CurrentTransaction);
        fixture.UserManager.Verify(m => m.UpdateSecurityStampAsync(It.IsAny<ApplicationUser>()), Times.Never);
        fixture.CacheInvalidator.Verify(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RotateSecurityStampAsync_UpdateFailure_ThrowsInvalidOperationExceptionAndRollsBack()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        ApplicationUser user = await fixture.SeedUserAsync("target");
        fixture.UserManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
        fixture.UserManager.Setup(m => m.UpdateSecurityStampAsync(user))
            .Returns(async () =>
            {
                fixture.DbContext.Roles.Add(new IdentityRole { Id = "sentinel-stamp", Name = "Sentinel", NormalizedName = "SENTINEL" });
                await fixture.DbContext.SaveChangesAsync();
                return IdentityResult.Failed(new IdentityError { Description = "Stamp update failed." });
            });

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Store.RotateSecurityStampAsync(
                new UserActionContext(UserId.Create(user.Id), UserId.Create("other-actor"))));

        Assert.Equal("The user's security stamp could not be updated.", ex.Message);
        Assert.Null(fixture.DbContext.Database.CurrentTransaction);
        Assert.False(await fixture.DbContext.Roles.AsNoTracking().AnyAsync(r => r.Id == "sentinel-stamp"));
        fixture.CacheInvalidator.Verify(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddRoleAsync_ConcurrentDuplicateInsert_ReturnsAlreadyMember()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        ApplicationUser user = await fixture.SeedUserAsync("target");
        IdentityRole role = await fixture.SeedRoleAsync("Editor");
        fixture.TransactionRecorder.Clear();
        fixture.TransactionRecorder.OnNextTransactionStarting = () => fixture.InsertUserRoleDirectlyAsync(user.Id, role.Id);

        fixture.UserManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
        fixture.RoleManager.Setup(m => m.FindByNameAsync("Editor")).ReturnsAsync(role);
        fixture.UserManager.Setup(m => m.UpdateSecurityStampAsync(user)).ReturnsAsync(IdentityResult.Success);

        RoleAdditionOutcome outcome = await fixture.Store.AddRoleAsync(UserId.Create(user.Id), "Editor");

        Assert.Equal(RoleAdditionStatus.AlreadyMember, outcome.Status);
        Assert.Equal(user.UserName, outcome.TargetName);
        Assert.Empty(fixture.DbContext.ChangeTracker.Entries());
        fixture.CacheInvalidator.Verify(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddClaimAsync_DuplicateClaim_ReturnsAlreadyExistsInsideSerializableTransaction()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        ApplicationUser user = await fixture.SeedUserAsync("target");
        fixture.DbContext.UserClaims.Add(new IdentityUserClaim<string>
        {
            UserId = user.Id,
            ClaimType = "department",
            ClaimValue = "sales"
        });
        await fixture.DbContext.SaveChangesAsync();
        fixture.DbContext.ChangeTracker.Clear();
        fixture.TransactionRecorder.Clear();

        fixture.UserManager.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);

        ClaimMutationOutcome outcome = await fixture.Store.AddClaimAsync(
            UserId.Create(user.Id),
            new UserClaim("department", "sales"));

        Assert.Equal(ClaimMutationStatus.AlreadyExists, outcome.Status);
        Assert.Equal(user.UserName, outcome.TargetName);
        Assert.Equal([IsolationLevel.Serializable], fixture.TransactionRecorder.IsolationLevels);
        fixture.UserManager.Verify(m => m.AddClaimAsync(It.IsAny<ApplicationUser>(), It.IsAny<Claim>()), Times.Never);
        fixture.CacheInvalidator.Verify(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private sealed class TransactionIsolationRecorder : DbTransactionInterceptor
    {
        public List<IsolationLevel> IsolationLevels { get; } = [];
        public Func<Task>? OnNextTransactionStarting { get; set; }

        public void Clear() => IsolationLevels.Clear();

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection,
            TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default)
        {
            if (OnNextTransactionStarting is not null)
            {
                Func<Task> hook = OnNextTransactionStarting;
                OnNextTransactionStarting = null;
                await hook();
            }

            IsolationLevels.Add(eventData.IsolationLevel);
            return result;
        }
    }

    private sealed class TestFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private TestFixture(
            SqliteConnection connection,
            ApplicationDbContext dbContext,
            TransactionIsolationRecorder transactionRecorder)
        {
            _connection = connection;
            DbContext = dbContext;
            TransactionRecorder = transactionRecorder;
            UserManager = new Mock<UserManager<ApplicationUser>>(
                Mock.Of<IUserStore<ApplicationUser>>(),
                null!, null!, null!, null!, null!, null!, null!, null!);
            RoleManager = new Mock<RoleManager<IdentityRole>>(
                Mock.Of<IRoleStore<IdentityRole>>(),
                null!, null!, null!, null!);
            CacheInvalidator = new Mock<ISecurityStampCacheInvalidator>();
            TimeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero));
            Store = new EfIdentityUserAdministrationStore(
                DbContext,
                UserManager.Object,
                RoleManager.Object,
                TimeProvider,
                CacheInvalidator.Object);
        }

        public ApplicationDbContext DbContext { get; }
        public TransactionIsolationRecorder TransactionRecorder { get; }
        public Mock<UserManager<ApplicationUser>> UserManager { get; }
        public Mock<RoleManager<IdentityRole>> RoleManager { get; }
        public Mock<ISecurityStampCacheInvalidator> CacheInvalidator { get; }
        public FakeTimeProvider TimeProvider { get; }
        public EfIdentityUserAdministrationStore Store { get; }

        public static async Task<TestFixture> CreateAsync()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();

            var recorder = new TransactionIsolationRecorder();
            DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite(connection)
                .AddInterceptors(recorder)
                .Options;

            var dbContext = new ApplicationDbContext(options);
            await dbContext.Database.EnsureCreatedAsync();

            return new TestFixture(connection, dbContext, recorder);
        }

        public async Task<ApplicationUser> SeedUserAsync(string id)
        {
            var user = new ApplicationUser
            {
                Id = id,
                UserName = $"{id}-name",
                NormalizedUserName = $"{id}-name".ToUpperInvariant(),
                Email = $"{id}@example.com",
                NormalizedEmail = $"{id}@example.com".ToUpperInvariant()
            };
            DbContext.Users.Add(user);
            await DbContext.SaveChangesAsync();
            DbContext.ChangeTracker.Clear();
            return user;
        }

        public async Task<IdentityRole> SeedRoleAsync(string name)
        {
            var role = new IdentityRole
            {
                Id = $"role-{name.ToLowerInvariant()}",
                Name = name,
                NormalizedName = name.ToUpperInvariant()
            };
            DbContext.Roles.Add(role);
            await DbContext.SaveChangesAsync();
            DbContext.ChangeTracker.Clear();
            return role;
        }

        public async Task SeedUserRoleAsync(string userId, string roleId)
        {
            DbContext.UserRoles.Add(new IdentityUserRole<string> { UserId = userId, RoleId = roleId });
            await DbContext.SaveChangesAsync();
            DbContext.ChangeTracker.Clear();
        }

        public async Task InsertUserRoleDirectlyAsync(string userId, string roleId)
        {
            await using DbCommand cmd = _connection.CreateCommand();
            cmd.CommandText = "INSERT INTO AspNetUserRoles (UserId, RoleId) VALUES ($userId, $roleId);";
            DbParameter userParam = cmd.CreateParameter();
            userParam.ParameterName = "$userId";
            userParam.Value = userId;
            cmd.Parameters.Add(userParam);
            DbParameter roleParam = cmd.CreateParameter();
            roleParam.ParameterName = "$roleId";
            roleParam.Value = roleId;
            cmd.Parameters.Add(roleParam);
            await cmd.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await DbContext.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
