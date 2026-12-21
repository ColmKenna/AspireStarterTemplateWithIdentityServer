using System.Data.Common;
using Duende.IdentityServer.EntityFramework.DbContexts;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Data.Adapters;
using IdentityServerProject.Security;
using IdentityServerProject.Services;
using IdentityServerProject.Services.Roles;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using PersistedGrant = Duende.IdentityServer.EntityFramework.Entities.PersistedGrant;

namespace IdentityServerProject.Admin.IntegrationTests.Roles;

public class EfRoleAdministrationStoreTests(AdminWebFactory factory) : IClassFixture<AdminWebFactory>
{
    [Fact]
    public Task Should_FilterAndPageByName_When_List() => factory.RunInScopeAsync(async sp =>
    {
        var store = sp.GetRequiredService<IRoleAdministrationStore>();
        foreach (string name in new[] { "List-Zulu", "Other", "List-Alpha" })
            Assert.Equal(RoleCreateOutcome.Succeeded, (await store.CreateRoleAsync(new() { Name = name })).Status);

        var page = await store.GetRolesAsync(new ListQuery("list-", Pagination.From(2, 1)));
        Assert.Equal(2, page.TotalCount);
        Assert.Equal("List-Zulu", Assert.Single(page.Items).Name);
        var all = await store.GetRolesAsync(new ListQuery(null, Pagination.From(1, 100)));
        Assert.Contains(all.Items, item => item.Name == "Other");
    });

    [Fact]
    public Task Should_PersistChangesAndRejectDuplicates_When_CreateWithFindAndDelete() => factory.RunInScopeAsync(async sp =>
    {
        var store = sp.GetRequiredService<IRoleAdministrationStore>();
        var dbContext = sp.GetRequiredService<ApplicationDbContext>();
        var created = await store.CreateRoleAsync(new() { Name = "Auditor" });
        Assert.Equal(RoleCreateOutcome.Succeeded, created.Status);
        var id = created.RoleId ?? throw new InvalidOperationException("Missing role ID");
        var persisted = await dbContext.Roles.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id.Value);
        Assert.NotNull(persisted);
        Assert.Equal("Auditor", persisted.Name);
        Assert.Equal(RoleCreateOutcome.NameCollision, (await store.CreateRoleAsync(new() { Name = "AUDITOR" })).Status);
        var deleted = await store.DeleteRoleAsync(id, "SysAdmin");
        Assert.Equal(RoleDeleteOutcome.Succeeded, deleted.Status);
        Assert.Empty(deleted.AffectedUserIds);
        Assert.Null(await dbContext.Roles.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id.Value));
        Assert.Equal(RoleDeleteOutcome.RoleNotFound, (await store.DeleteRoleAsync(id, "SysAdmin")).Status);
    });

    [Fact]
    public Task Should_ProtectAdministratorIgnoringCase_When_Delete() => factory.RunInScopeAsync(async sp =>
    {
        var store = sp.GetRequiredService<IRoleAdministrationStore>();
        var created = await store.CreateRoleAsync(new() { Name = "SysAdmin" });
        var id = created.RoleId ?? throw new InvalidOperationException("Missing role ID");
        Assert.Equal(RoleDeleteOutcome.ProtectedRoleBlocked, (await store.DeleteRoleAsync(id, "sysadmin")).Status);
        var roles = await store.GetRolesAsync(new ListQuery("SysAdmin", Pagination.From(1, 10)));
        var protectedRole = Assert.Single(roles.Items, r => r.Id == id);
        Assert.True(protectedRole.IsProtected);
    });

    [Fact]
    public Task Should_ReturnIdentityError_When_EmptyName() => factory.RunInScopeAsync(async sp =>
    {
        var store = sp.GetRequiredService<IRoleAdministrationStore>();
        var result = await store.CreateRoleAsync(new() { Name = "" });
        Assert.Equal(RoleCreateOutcome.ValidationFailed, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Null(result.RoleId);
    });

    [Fact]
    public Task Should_MatchNormalizedPrefixIgnoringCaseAndExcludeMidString_When_List() => factory.RunInScopeAsync(async sp =>
    {
        string tag = Guid.NewGuid().ToString("N");
        var store = sp.GetRequiredService<IRoleAdministrationStore>();
        Assert.Equal(RoleCreateOutcome.Succeeded, (await store.CreateRoleAsync(new() { Name = $"{tag}-PrefixRole" })).Status);
        Assert.Equal(RoleCreateOutcome.Succeeded, (await store.CreateRoleAsync(new() { Name = $"Other-{tag}-MidRole" })).Status);

        ListResult<RoleListItem> result =
            await store.GetRolesAsync(new ListQuery($"  {tag.ToLowerInvariant()}-prefix  ", Pagination.From(1, 10)));

        RoleListItem item = Assert.Single(result.Items);
        Assert.Equal($"{tag}-PrefixRole", item.Name);

        ListResult<RoleListItem> midResult =
            await store.GetRolesAsync(new ListQuery("midrole", Pagination.From(1, 10)));
        Assert.DoesNotContain(midResult.Items, r => r.Name == $"Other-{tag}-MidRole");
    });

    [Fact]
    public Task Should_UseRoleNameIndexPrefixSeekWithoutLeadingWildcard_When_GetRolesWithFilter() => factory.RunInScopeAsync(async sp =>
    {
        ApplicationDbContext db = sp.GetRequiredService<ApplicationDbContext>();
        await using var connection = SqlitePlanDatabase.Snapshot(db.Database.GetDbConnection());

        var capture = new ListQuerySqlCaptureInterceptor();
        DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(capture)
            .Options;

        await using var interceptedDb = new ApplicationDbContext(options);
        var store = new EfRoleAdministrationStore(
            interceptedDb,
            sp.GetRequiredService<RoleManager<IdentityRole>>());

        await store.GetRolesAsync(new ListQuery("  role%_[]  ", Pagination.From(1, 20)));

        Assert.Equal(2, capture.Commands.Count);
        ListQuerySqlCaptureInterceptor.AssertAllLikePatternsArePrefixOnly(
            capture.Commands,
            expectedPattern: "ROLE[%][_][[][]]%");

        foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in capture.Commands)
        {
            Assert.DoesNotContain("UPPER(", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("NormalizedName", sql, StringComparison.Ordinal);

            List<string> planLines =
                await ListQuerySqlCaptureInterceptor.ExplainQueryPlanWithLiteralLikeAsync(connection, sql, parameters);
            Assert.Contains(planLines, line => line.Contains("RoleNameIndex", StringComparison.Ordinal));
            Assert.DoesNotContain(planLines, line =>
                line.StartsWith("SCAN ", StringComparison.OrdinalIgnoreCase));
        }
    });

    [Fact]
    public Task Should_RotateSecurityStampsAndEvictCacheAfterCommit_When_DeleteRoleWithAssignedUsers() =>
        factory.RunInScopeAsync(async sp =>
        {
            string tag = Guid.NewGuid().ToString("N");
            var dbContext = sp.GetRequiredService<ApplicationDbContext>();
            var roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            var userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();

            var role = new IdentityRole($"DeleteRevoke-{tag}");
            Assert.True((await roleManager.CreateAsync(role)).Succeeded);

            var member1 = new ApplicationUser { UserName = $"member1-{tag}", Email = $"m1-{tag}@sales.local" };
            var member2 = new ApplicationUser { UserName = $"member2-{tag}", Email = $"m2-{tag}@sales.local" };
            var unaffected = new ApplicationUser { UserName = $"other-{tag}", Email = $"o-{tag}@sales.local" };
            Assert.True((await userManager.CreateAsync(member1, "Password123!")).Succeeded);
            Assert.True((await userManager.CreateAsync(member2, "Password123!")).Succeeded);
            Assert.True((await userManager.CreateAsync(unaffected, "Password123!")).Succeeded);
            Assert.True((await userManager.AddToRoleAsync(member1, role.Name!)).Succeeded);
            Assert.True((await userManager.AddToRoleAsync(member2, role.Name!)).Succeeded);

            string stamp1Before = (await userManager.GetSecurityStampAsync(member1))!;
            string stamp2Before = (await userManager.GetSecurityStampAsync(member2))!;
            string unaffectedStampBefore = (await userManager.GetSecurityStampAsync(unaffected))!;
            string concurrency1Before = member1.ConcurrencyStamp!;
            string concurrency2Before = member2.ConcurrencyStamp!;
            string unaffectedConcurrencyBefore = unaffected.ConcurrencyStamp!;

            var evictedUserIds = new List<string>();
            bool transactionActiveDuringEviction = false;
            var invalidator = new Mock<ISecurityStampCacheInvalidator>();
            invalidator
                .Setup(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, CancellationToken>((uid, _) =>
                {
                    if (dbContext.Database.CurrentTransaction is not null)
                        transactionActiveDuringEviction = true;
                    evictedUserIds.Add(uid);
                })
                .Returns(Task.CompletedTask);

            var store = new EfRoleAdministrationStore(dbContext, roleManager, invalidator.Object);

            var deleted = await store.DeleteRoleAsync(RoleId.Create(role.Id), "SysAdmin");

            Assert.Equal(RoleDeleteOutcome.Succeeded, deleted.Status);
            Assert.Equal(role.Name, deleted.TargetName);
            Assert.Equal(
                new[] { UserId.Create(member1.Id), UserId.Create(member2.Id) }.OrderBy(x => x.Value),
                deleted.AffectedUserIds.OrderBy(x => x.Value));

            Assert.False(transactionActiveDuringEviction);
            Assert.Equal(
                new[] { member1.Id, member2.Id }.OrderBy(x => x),
                evictedUserIds.OrderBy(x => x));

            dbContext.ChangeTracker.Clear();
            ApplicationUser member1After = await dbContext.Users.AsNoTracking().SingleAsync(u => u.Id == member1.Id);
            ApplicationUser member2After = await dbContext.Users.AsNoTracking().SingleAsync(u => u.Id == member2.Id);
            ApplicationUser unaffectedAfter = await dbContext.Users.AsNoTracking().SingleAsync(u => u.Id == unaffected.Id);

            Assert.False(string.IsNullOrWhiteSpace(member1After.SecurityStamp));
            Assert.False(string.IsNullOrWhiteSpace(member2After.SecurityStamp));
            Assert.False(string.IsNullOrWhiteSpace(member1After.ConcurrencyStamp));
            Assert.False(string.IsNullOrWhiteSpace(member2After.ConcurrencyStamp));
            Assert.NotEqual(stamp1Before, member1After.SecurityStamp);
            Assert.NotEqual(stamp2Before, member2After.SecurityStamp);
            Assert.NotEqual(concurrency1Before, member1After.ConcurrencyStamp);
            Assert.NotEqual(concurrency2Before, member2After.ConcurrencyStamp);
            Assert.Equal(unaffectedStampBefore, unaffectedAfter.SecurityStamp);
            Assert.Equal(unaffectedConcurrencyBefore, unaffectedAfter.ConcurrencyStamp);
            Assert.Null(await roleManager.FindByIdAsync(role.Id));
        });

    [Fact]
    public Task Should_RollbackAndNotEvictCache_When_SecurityStampRotationFailsDuringDeleteRole() =>
        factory.RunInScopeAsync(async sp =>
        {
            string tag = Guid.NewGuid().ToString("N");
            await using var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();

            var failingInterceptor = new FailingAspNetUsersUpdateInterceptor(failOnAttempt: 2);
            DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite(connection)
                .AddInterceptors(failingInterceptor)
                .Options;

            await using var interceptedDb = new ApplicationDbContext(options);
            await interceptedDb.Database.EnsureCreatedAsync();

            using var roleStore = new RoleStore<IdentityRole>(interceptedDb);
            using var roleManager = new RoleManager<IdentityRole>(
                roleStore,
                [new RoleValidator<IdentityRole>()],
                sp.GetRequiredService<ILookupNormalizer>(),
                sp.GetRequiredService<IdentityErrorDescriber>(),
                sp.GetRequiredService<ILogger<RoleManager<IdentityRole>>>());

            var role = new IdentityRole($"DeleteFail-{tag}");
            Assert.True((await roleManager.CreateAsync(role)).Succeeded);

            const int memberCount = 505;
            var initialStamps = new Dictionary<string, (string SecurityStamp, string ConcurrencyStamp)>(memberCount);
            var users = new List<ApplicationUser>(memberCount);
            var userRoles = new List<IdentityUserRole<string>>(memberCount);

            for (int i = 0; i < memberCount; i++)
            {
                string securityStamp = $"initial-stamp-{i}-{tag}";
                string concurrencyStamp = $"initial-concurrency-{i}-{tag}";
                var user = new ApplicationUser
                {
                    Id = $"fail-user-{i:D4}-{tag}",
                    UserName = $"failmember-{i}-{tag}",
                    NormalizedUserName = $"FAILMEMBER-{i}-{tag}",
                    Email = $"fm-{i}-{tag}@sales.local",
                    NormalizedEmail = $"FM-{i}-{tag}@SALES.LOCAL",
                    SecurityStamp = securityStamp,
                    ConcurrencyStamp = concurrencyStamp
                };
                users.Add(user);
                userRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = role.Id });
                initialStamps[user.Id] = (securityStamp, concurrencyStamp);
            }

            interceptedDb.Users.AddRange(users);
            interceptedDb.UserRoles.AddRange(userRoles);
            await interceptedDb.SaveChangesAsync();
            interceptedDb.ChangeTracker.Clear();

            var invalidator = new Mock<ISecurityStampCacheInvalidator>();
            var store = new EfRoleAdministrationStore(interceptedDb, roleManager, invalidator.Object);

            failingInterceptor.Enable();

            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => store.DeleteRoleAsync(RoleId.Create(role.Id), "SysAdmin"));
            Assert.Contains("Simulated AspNetUsers update failure", ex.Message, StringComparison.Ordinal);

            invalidator.Verify(
                i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never);

            interceptedDb.ChangeTracker.Clear();
            Assert.NotNull(await interceptedDb.Roles.AsNoTracking().SingleOrDefaultAsync(r => r.Id == role.Id));
            Assert.Equal(memberCount, await interceptedDb.UserRoles.AsNoTracking().CountAsync(ur => ur.RoleId == role.Id));

            // Every member — including the 500 updated in chunk 1 before chunk 2 failed — must be rolled back.
            var persistedUsers = await interceptedDb.Users
                .AsNoTracking()
                .Where(u => initialStamps.Keys.Contains(u.Id))
                .Select(u => new { u.Id, u.SecurityStamp, u.ConcurrencyStamp })
                .ToListAsync();
            Assert.Equal(memberCount, persistedUsers.Count);
            foreach (var persisted in persistedUsers)
            {
                (string expectedSecurityStamp, string expectedConcurrencyStamp) = initialStamps[persisted.Id];
                Assert.Equal(expectedSecurityStamp, persisted.SecurityStamp);
                Assert.Equal(expectedConcurrencyStamp, persisted.ConcurrencyStamp);
            }
        });

    [Fact]
    public Task Should_ExecuteConstantSqlCommandsPerChunk_When_DeleteRoleWithManyMembers() =>
        factory.RunInScopeAsync(async sp =>
        {
            string tag = Guid.NewGuid().ToString("N");
            var dbContext = sp.GetRequiredService<ApplicationDbContext>();
            var roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            var store = sp.GetRequiredService<IRoleAdministrationStore>();

            var role = new IdentityRole($"ConstSql-{tag}");
            Assert.True((await roleManager.CreateAsync(role)).Succeeded);

            const int memberCount = 60;
            var initialStamps = new Dictionary<string, (string SecurityStamp, string ConcurrencyStamp)>(memberCount);
            var users = new List<ApplicationUser>(memberCount);
            var userRoles = new List<IdentityUserRole<string>>(memberCount);

            for (int i = 0; i < memberCount; i++)
            {
                string securityStamp = $"const-stamp-{i}-{tag}";
                string concurrencyStamp = $"const-concurrency-{i}-{tag}";
                var user = new ApplicationUser
                {
                    Id = $"const-user-{i:D4}-{tag}",
                    UserName = $"constmember-{i}-{tag}",
                    NormalizedUserName = $"CONSTMEMBER-{i}-{tag}",
                    Email = $"cm-{i}-{tag}@sales.local",
                    NormalizedEmail = $"CM-{i}-{tag}@SALES.LOCAL",
                    SecurityStamp = securityStamp,
                    ConcurrencyStamp = concurrencyStamp
                };
                users.Add(user);
                userRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = role.Id });
                initialStamps[user.Id] = (securityStamp, concurrencyStamp);
            }

            dbContext.Users.AddRange(users);
            dbContext.UserRoles.AddRange(userRoles);
            await dbContext.SaveChangesAsync();
            dbContext.ChangeTracker.Clear();

            ConfigurationDbCommandCounter capture = factory.IdentityCommands.BeginCapture();

            var deleted = await store.DeleteRoleAsync(RoleId.Create(role.Id), "SysAdmin");

            Assert.Equal(RoleDeleteOutcome.Succeeded, deleted.Status);
            Assert.Equal(memberCount, deleted.AffectedUserIds.Count);
            Assert.Empty(dbContext.ChangeTracker.Entries<ApplicationUser>());

            // 1 FindByIdAsync SELECT before the transaction + 3 statements inside the transaction:
            // SELECT distinct UserId from AspNetUserRoles, DELETE AspNetRoles, and 1 chunked UPDATE AspNetUsers.
            Assert.Equal(4, capture.Commands.Count);
            int userUpdates = capture.Commands.Count(sql =>
                sql.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) &&
                sql.Contains("AspNetUsers", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(1, userUpdates);

            var persistedUsers = await dbContext.Users
                .AsNoTracking()
                .Where(u => initialStamps.Keys.Contains(u.Id))
                .Select(u => new { u.Id, u.SecurityStamp, u.ConcurrencyStamp })
                .ToListAsync();
            Assert.Equal(memberCount, persistedUsers.Count);
            foreach (var persisted in persistedUsers)
            {
                (string priorSecurityStamp, string priorConcurrencyStamp) = initialStamps[persisted.Id];
                Assert.False(string.IsNullOrWhiteSpace(persisted.SecurityStamp));
                Assert.False(string.IsNullOrWhiteSpace(persisted.ConcurrencyStamp));
                Assert.NotEqual(priorSecurityStamp, persisted.SecurityStamp);
                Assert.NotEqual(priorConcurrencyStamp, persisted.ConcurrencyStamp);
            }
        });

    [Fact]
    public Task Should_RotateAllChunksWithoutTrackingUsers_When_DeleteRoleExceedsBatchSize() =>
        factory.RunInScopeAsync(async sp =>
        {
            string tag = Guid.NewGuid().ToString("N");
            var dbContext = sp.GetRequiredService<ApplicationDbContext>();
            var roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            var store = sp.GetRequiredService<IRoleAdministrationStore>();

            var role = new IdentityRole($"MultiChunk-{tag}");
            Assert.True((await roleManager.CreateAsync(role)).Succeeded);

            const int memberCount = 550;
            var initialStamps = new Dictionary<string, (string SecurityStamp, string ConcurrencyStamp)>(memberCount);
            var users = new List<ApplicationUser>(memberCount + 1);
            var userRoles = new List<IdentityUserRole<string>>(memberCount);

            for (int i = 0; i < memberCount; i++)
            {
                string securityStamp = $"chunk-stamp-{i}-{tag}";
                string concurrencyStamp = $"chunk-concurrency-{i}-{tag}";
                var user = new ApplicationUser
                {
                    Id = $"chunk-user-{i:D4}-{tag}",
                    UserName = $"chunkmember-{i}-{tag}",
                    NormalizedUserName = $"CHUNKMEMBER-{i}-{tag}",
                    Email = $"chunk-{i}-{tag}@sales.local",
                    NormalizedEmail = $"CHUNK-{i}-{tag}@SALES.LOCAL",
                    SecurityStamp = securityStamp,
                    ConcurrencyStamp = concurrencyStamp
                };
                users.Add(user);
                userRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = role.Id });
                initialStamps[user.Id] = (securityStamp, concurrencyStamp);
            }

            string unaffectedStampBefore = $"unaffected-stamp-{tag}";
            string unaffectedConcurrencyBefore = $"unaffected-concurrency-{tag}";
            var unaffected = new ApplicationUser
            {
                Id = $"chunk-unaffected-{tag}",
                UserName = $"chunkunaffected-{tag}",
                NormalizedUserName = $"CHUNKUNAFFECTED-{tag}",
                Email = $"chunk-u-{tag}@sales.local",
                NormalizedEmail = $"CHUNK-U-{tag}@SALES.LOCAL",
                SecurityStamp = unaffectedStampBefore,
                ConcurrencyStamp = unaffectedConcurrencyBefore
            };
            users.Add(unaffected);

            dbContext.Users.AddRange(users);
            dbContext.UserRoles.AddRange(userRoles);
            await dbContext.SaveChangesAsync();
            dbContext.ChangeTracker.Clear();

            ConfigurationDbCommandCounter capture = factory.IdentityCommands.BeginCapture();

            var deleted = await store.DeleteRoleAsync(RoleId.Create(role.Id), "SysAdmin");

            Assert.Equal(RoleDeleteOutcome.Succeeded, deleted.Status);
            Assert.Equal(memberCount, deleted.AffectedUserIds.Count);
            Assert.Empty(dbContext.ChangeTracker.Entries<ApplicationUser>());

            // 1 FindByIdAsync + 1 SELECT distinct UserIds + 1 DELETE role + 2 chunked UPDATE AspNetUsers (500 + 50).
            Assert.Equal(5, capture.Commands.Count);
            int userUpdates = capture.Commands.Count(sql =>
                sql.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) &&
                sql.Contains("AspNetUsers", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(2, userUpdates);

            var persistedUsers = await dbContext.Users
                .AsNoTracking()
                .Where(u => initialStamps.Keys.Contains(u.Id))
                .Select(u => new { u.Id, u.SecurityStamp, u.ConcurrencyStamp })
                .ToListAsync();
            Assert.Equal(memberCount, persistedUsers.Count);
            foreach (var persisted in persistedUsers)
            {
                (string priorSecurityStamp, string priorConcurrencyStamp) = initialStamps[persisted.Id];
                Assert.False(string.IsNullOrWhiteSpace(persisted.SecurityStamp));
                Assert.False(string.IsNullOrWhiteSpace(persisted.ConcurrencyStamp));
                Assert.NotEqual(priorSecurityStamp, persisted.SecurityStamp);
                Assert.NotEqual(priorConcurrencyStamp, persisted.ConcurrencyStamp);
            }

            ApplicationUser unaffectedAfter = await dbContext.Users.AsNoTracking().SingleAsync(u => u.Id == unaffected.Id);
            Assert.Equal(unaffectedStampBefore, unaffectedAfter.SecurityStamp);
            Assert.Equal(unaffectedConcurrencyBefore, unaffectedAfter.ConcurrencyStamp);
            Assert.Null(await dbContext.Roles.AsNoTracking().SingleOrDefaultAsync(r => r.Id == role.Id));
        });

    [Fact]
    public Task Should_RevokeStampsCacheGrantsAndSendBackChannelLogout_When_RoleServiceDeletesAssignedRole() =>
        factory.RunInScopeAsync(async sp =>
        {
            string tag = Guid.NewGuid().ToString("N");
            var roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            var userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var stampCache = sp.GetRequiredService<ISecurityStampCache>();
            var grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            var roleService = sp.GetRequiredService<IRoleService>();

            var role = new IdentityRole($"E2ERevoke-{tag}");
            Assert.True((await roleManager.CreateAsync(role)).Succeeded);

            var member = new ApplicationUser { UserName = $"e2emember-{tag}", Email = $"e2e-{tag}@sales.local" };
            var unaffected = new ApplicationUser { UserName = $"e2eother-{tag}", Email = $"e2eo-{tag}@sales.local" };
            Assert.True((await userManager.CreateAsync(member, "Password123!")).Succeeded);
            Assert.True((await userManager.CreateAsync(unaffected, "Password123!")).Succeeded);
            Assert.True((await userManager.AddToRoleAsync(member, role.Name!)).Succeeded);

            string stampBefore = (await userManager.GetSecurityStampAsync(member))!;

            // Prime MemorySecurityStampCache with the pre-deletion stamp.
            string? cachedBefore = await stampCache.GetOrFetchAsync(
                member.Id,
                _ => Task.FromResult<string?>(stampBefore));
            Assert.Equal(stampBefore, cachedBefore);

            grantDb.PersistedGrants.AddRange(
                new PersistedGrant
                {
                    Key = $"grant-member-{tag}",
                    Type = "refresh_token",
                    SubjectId = member.Id,
                    ClientId = $"client-a-{tag}",
                    CreationTime = DateTime.UtcNow,
                    Data = "{}"
                },
                new PersistedGrant
                {
                    Key = $"grant-other-{tag}",
                    Type = "refresh_token",
                    SubjectId = unaffected.Id,
                    ClientId = $"client-b-{tag}",
                    CreationTime = DateTime.UtcNow,
                    Data = "{}"
                });
            await grantDb.SaveChangesAsync();

            var result = await roleService.DeleteRoleAsync(RoleId.Create(role.Id));

            Assert.True(result.Succeeded);

            // Security stamp rotated in DB
            var dbContext = sp.GetRequiredService<ApplicationDbContext>();
            dbContext.ChangeTracker.Clear();
            string stampAfter = (await dbContext.Users.AsNoTracking().SingleAsync(u => u.Id == member.Id)).SecurityStamp!;
            Assert.NotEqual(stampBefore, stampAfter);

            // Cache was evicted so next lookup fetches the new stamp instead of returning stale stampBefore
            bool fetchedFromDb = false;
            string? cachedAfter = await stampCache.GetOrFetchAsync(member.Id, _ =>
            {
                fetchedFromDb = true;
                return Task.FromResult<string?>(stampAfter);
            });
            Assert.True(fetchedFromDb);
            Assert.Equal(stampAfter, cachedAfter);

            // Member's persisted grants deleted, unaffected user's grant untouched
            Assert.False(await grantDb.PersistedGrants.AsNoTracking().AnyAsync(g => g.SubjectId == member.Id));
            Assert.True(await grantDb.PersistedGrants.AsNoTracking().AnyAsync(g => g.SubjectId == unaffected.Id));

            // Back-channel logout notification sent for member with their client ID
            Assert.Contains(factory.BackChannelLogout.Calls, call =>
                call.SubjectId == member.Id &&
                call.ClientIds is not null &&
                call.ClientIds.Contains($"client-a-{tag}"));
        });

    private sealed class FailingAspNetUsersUpdateInterceptor(int failOnAttempt) : DbCommandInterceptor
    {
        private bool _enabled;
        private int _updateAttempts;

        public void Enable() => _enabled = true;

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result)
        {
            ThrowIfTargetUpdate(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            ThrowIfTargetUpdate(command);
            return ValueTask.FromResult(result);
        }

        private void ThrowIfTargetUpdate(DbCommand command)
        {
            if (!_enabled) return;

            if (command.CommandText.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("AspNetUsers", StringComparison.OrdinalIgnoreCase))
            {
                int attempt = Interlocked.Increment(ref _updateAttempts);
                if (attempt == failOnAttempt)
                    throw new InvalidOperationException("Simulated AspNetUsers update failure during stamp rotation.");
            }
        }
    }
}
