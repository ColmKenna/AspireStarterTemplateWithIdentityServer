using IdentityServerProject.Data;
using IdentityServerProject.Data.Adapters;
using IdentityServerProject.Security;
using IdentityServerProject.Services;
using IdentityServerProject.Services.Roles;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Data;

public class EfRoleAdministrationStoreTests
{
    [Fact]
    public async Task GetRolesAsync_MarksProtectedSysAdminRoleAndLeavesOtherRolesUnprotected()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        await fixture.SeedRoleAsync(ProtectedAdminRoles.SysAdmin);
        await fixture.SeedRoleAsync("Editor");

        ListResult<RoleListItem> result = await fixture.Store.GetRolesAsync(new ListQuery(null, Pagination.From(1, 20)));

        Assert.Equal(2, result.TotalCount);
        RoleListItem sysAdmin = Assert.Single(result.Items, r => r.Name == ProtectedAdminRoles.SysAdmin);
        RoleListItem editor = Assert.Single(result.Items, r => r.Name == "Editor");
        Assert.True(sysAdmin.IsProtected);
        Assert.False(editor.IsProtected);
    }

    [Fact]
    public async Task CreateRoleAsync_ExistingRole_ReturnsNameCollisionWithoutCreatingRole()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        var existing = new IdentityRole("Auditor");
        fixture.RoleManager.Setup(m => m.FindByNameAsync("Auditor")).ReturnsAsync(existing);

        (RoleCreateOutcome status, RoleId? roleId, string? errorMessage) =
            await fixture.Store.CreateRoleAsync(new RoleCreateInputModel { Name = "Auditor" });

        Assert.Equal(RoleCreateOutcome.NameCollision, status);
        Assert.Null(roleId);
        Assert.Null(errorMessage);
        fixture.RoleManager.Verify(m => m.CreateAsync(It.IsAny<IdentityRole>()), Times.Never);
    }

    [Fact]
    public async Task CreateRoleAsync_ValidationFailure_RollsBackAndFormatsErrors()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        fixture.RoleManager.Setup(m => m.FindByNameAsync("BadRole")).ReturnsAsync((IdentityRole?)null);
        fixture.RoleManager.Setup(m => m.CreateAsync(It.IsAny<IdentityRole>()))
            .ReturnsAsync(IdentityResult.Failed(
                new IdentityError { Description = "Invalid role name." },
                new IdentityError { Description = "Must be alphanumeric." }));

        (RoleCreateOutcome status, RoleId? roleId, string? errorMessage) =
            await fixture.Store.CreateRoleAsync(new RoleCreateInputModel { Name = "BadRole" });

        Assert.Equal(RoleCreateOutcome.ValidationFailed, status);
        Assert.Null(roleId);
        Assert.Equal("Invalid role name. Must be alphanumeric.", errorMessage);
        Assert.Null(fixture.DbContext.Database.CurrentTransaction);
    }

    [Fact]
    public async Task DeleteRoleAsync_ProtectedRole_ReturnsProtectedRoleBlockedIgnoringCase()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        IdentityRole role = await fixture.SeedRoleAsync(ProtectedAdminRoles.SysAdmin);
        fixture.RoleManager.Setup(m => m.FindByIdAsync(role.Id)).ReturnsAsync(role);

        (RoleDeleteOutcome status, string targetName, IReadOnlyList<UserId> affectedUserIds) =
            await fixture.Store.DeleteRoleAsync(RoleId.Create(role.Id), "sysadmin");

        Assert.Equal(RoleDeleteOutcome.ProtectedRoleBlocked, status);
        Assert.Equal(ProtectedAdminRoles.SysAdmin, targetName);
        Assert.Empty(affectedUserIds);
        fixture.RoleManager.Verify(m => m.DeleteAsync(It.IsAny<IdentityRole>()), Times.Never);
        fixture.CacheInvalidator.Verify(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteRoleAsync_MoreThanOneBatchOfMembers_RotatesAllStampsAndInvalidatesCacheAfterCommit()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        IdentityRole role = await fixture.SeedRoleAsync("BulkRole");
        const int memberCount = 505;
        var initialStamps = new Dictionary<string, (string SecurityStamp, string ConcurrencyStamp)>(memberCount);

        var users = new List<ApplicationUser>(memberCount);
        var userRoles = new List<IdentityUserRole<string>>(memberCount);
        for (int i = 0; i < memberCount; i++)
        {
            string id = $"bulk-user-{i:D4}";
            string securityStamp = $"stamp-{i}";
            string concurrencyStamp = $"concurrency-{i}";
            initialStamps[id] = (securityStamp, concurrencyStamp);
            users.Add(new ApplicationUser
            {
                Id = id,
                UserName = id,
                NormalizedUserName = id.ToUpperInvariant(),
                SecurityStamp = securityStamp,
                ConcurrencyStamp = concurrencyStamp
            });
            userRoles.Add(new IdentityUserRole<string> { UserId = id, RoleId = role.Id });
        }

        fixture.DbContext.Users.AddRange(users);
        fixture.DbContext.UserRoles.AddRange(userRoles);
        await fixture.DbContext.SaveChangesAsync();
        fixture.DbContext.ChangeTracker.Clear();

        fixture.RoleManager.Setup(m => m.FindByIdAsync(role.Id)).ReturnsAsync(role);
        fixture.RoleManager.Setup(m => m.DeleteAsync(role)).ReturnsAsync(IdentityResult.Success);

        var evictedUserIds = new HashSet<string>();
        bool transactionActiveDuringInvalidation = false;
        fixture.CacheInvalidator
            .Setup(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((userId, _) =>
            {
                if (fixture.DbContext.Database.CurrentTransaction is not null)
                    transactionActiveDuringInvalidation = true;
                evictedUserIds.Add(userId);
            })
            .Returns(Task.CompletedTask);

        (RoleDeleteOutcome status, string targetName, IReadOnlyList<UserId> affectedUserIds) =
            await fixture.Store.DeleteRoleAsync(RoleId.Create(role.Id), ProtectedAdminRoles.SysAdmin);

        Assert.Equal(RoleDeleteOutcome.Succeeded, status);
        Assert.Equal("BulkRole", targetName);
        Assert.Equal(memberCount, affectedUserIds.Count);
        Assert.False(transactionActiveDuringInvalidation);
        Assert.Equal(memberCount, evictedUserIds.Count);

        List<ApplicationUser> updatedUsers = await fixture.DbContext.Users.AsNoTracking().ToListAsync();
        Assert.Equal(memberCount, updatedUsers.Count);
        foreach (ApplicationUser user in updatedUsers)
        {
            (string oldSecurity, string oldConcurrency) = initialStamps[user.Id];
            Assert.NotEqual(oldSecurity, user.SecurityStamp);
            Assert.NotEqual(oldConcurrency, user.ConcurrencyStamp);
        }
    }

    private sealed class TestFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private TestFixture(SqliteConnection connection, ApplicationDbContext dbContext)
        {
            _connection = connection;
            DbContext = dbContext;
            RoleManager = new Mock<RoleManager<IdentityRole>>(
                Mock.Of<IRoleStore<IdentityRole>>(),
                null!, null!, null!, null!);
            CacheInvalidator = new Mock<ISecurityStampCacheInvalidator>();
            Store = new EfRoleAdministrationStore(DbContext, RoleManager.Object, CacheInvalidator.Object);
        }

        public ApplicationDbContext DbContext { get; }
        public Mock<RoleManager<IdentityRole>> RoleManager { get; }
        public Mock<ISecurityStampCacheInvalidator> CacheInvalidator { get; }
        public EfRoleAdministrationStore Store { get; }

        public static async Task<TestFixture> CreateAsync()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();

            DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite(connection)
                .Options;

            var dbContext = new ApplicationDbContext(options);
            await dbContext.Database.EnsureCreatedAsync();

            return new TestFixture(connection, dbContext);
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

        public async ValueTask DisposeAsync()
        {
            await DbContext.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
