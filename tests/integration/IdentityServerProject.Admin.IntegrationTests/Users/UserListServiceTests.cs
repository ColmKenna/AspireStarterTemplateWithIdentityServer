using System.Data.Common;
using System.Text.RegularExpressions;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Data.Adapters;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Users;

/// <summary>
///     Integration tests for <see cref="UserListService" /> exercised against the
///     shared SQLite in-memory database provided by <see cref="AdminWebFactory" />.
/// </summary>
public class UserListServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public UserListServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private static ApplicationUser MakeUser(string tag, string suffix, bool lockedOut = false) => new()
    {
        Id = $"{tag}-user-{suffix}",
        UserName = $"{tag}-username-{suffix}",
        NormalizedUserName = $"{tag}-username-{suffix}".ToUpperInvariant(),
        Email = $"{tag}-email-{suffix}@example.com",
        NormalizedEmail = $"{tag}-email-{suffix}@example.com".ToUpperInvariant(),
        FullName = $"Full Name {suffix}",
        EmailConfirmed = true,
        LockoutEnabled = true,
        LockoutEnd = lockedOut ? DateTimeOffset.UtcNow.AddDays(1) : null,
        SecurityStamp = Guid.NewGuid().ToString("D")
    };

    private async Task SeedAsync(params ApplicationUser[] users)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext db = sp.GetRequiredService<ApplicationDbContext>();
            db.Users.AddRange(users);
            await db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task Should_ReturnOnlyMatchingUser_When_GetUsersFilteringByUserName()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeUser(tag, "alpha"), MakeUser(tag, "beta"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserListService service = sp.GetRequiredService<IUserListService>();

            ListResult<UserListItem> result =
                await service.GetUsersAsync(new ListQuery($"{tag}-username-alpha", Pagination.From(1, 10)));

            UserListItem item = Assert.Single(result.Items);
            Assert.Equal($"{tag}-user-alpha", item.Id);
        });
    }

    [Fact]
    public async Task Should_ReturnOnlyMatchingUser_When_GetUsersFilteringByEmail()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeUser(tag, "gamma"), MakeUser(tag, "delta"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserListService service = sp.GetRequiredService<IUserListService>();

            ListResult<UserListItem> result =
                await service.GetUsersAsync(new ListQuery($"{tag}-email-delta", Pagination.From(1, 10)));

            UserListItem item = Assert.Single(result.Items);
            Assert.Equal($"{tag}-user-delta", item.Id);
        });
    }

    [Fact]
    public async Task Should_ReturnCorrectPageAndTotalCount_When_GetUsersWithPagination()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(
            MakeUser(tag, "1"), MakeUser(tag, "2"), MakeUser(tag, "3"),
            MakeUser(tag, "4"), MakeUser(tag, "5"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserListService service = sp.GetRequiredService<IUserListService>();

            ListResult<UserListItem> result = await service.GetUsersAsync(new ListQuery(tag, Pagination.From(2, 2)));

            Assert.Equal(2, result.Items.Count);
            Assert.Equal(5, result.TotalCount);
            Assert.Equal(2, result.PageNumber);
        });
    }

    [Fact]
    public async Task Should_ReturnEmptyItemsWithCorrectTotalCount_When_GetUsersWithPageNumberBeyondLastPage()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeUser(tag, "1"), MakeUser(tag, "2"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserListService service = sp.GetRequiredService<IUserListService>();

            ListResult<UserListItem> result = await service.GetUsersAsync(new ListQuery(tag, Pagination.From(99, 10)));

            Assert.Empty(result.Items);
            Assert.Equal(2, result.TotalCount);
            Assert.Equal(99, result.PageNumber);
        });
    }

    [Fact]
    public async Task Should_MapIsLockedOutTrue_When_GetUsersWithUserLockedOut()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeUser(tag, "locked", true));

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserListService service = sp.GetRequiredService<IUserListService>();

            ListResult<UserListItem> result = await service.GetUsersAsync(new ListQuery(tag, Pagination.From(1, 10)));

            Assert.True(Assert.Single(result.Items).IsLockedOut);
        });
    }

    [Fact]
    public async Task Should_ClearLockoutEnd_When_UnlockUserWithLockedUser()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser user = MakeUser(tag, "unlocktarget", true);
        await SeedAsync(user);

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserListService service = sp.GetRequiredService<IUserListService>();

            UserUnlockResult result = await service.UnlockUserAsync(UserId.Create(user.Id));

            Assert.Equal(UserUnlockStatus.Succeeded, result.Status);

            ListResult<UserListItem> listResult =
                await service.GetUsersAsync(new ListQuery(tag, Pagination.From(1, 10)));
            Assert.False(Assert.Single(listResult.Items).IsLockedOut);
        });
    }

    [Fact]
    public async Task Should_SortCaseInsensitivelyAcrossPages_When_GetUsersWithMixedCaseUserNames()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser MakeMixedCaseUser(string name) => new()
        {
            Id = $"{tag}-{name.ToLowerInvariant()}",
            UserName = $"{tag}-{name}",
            NormalizedUserName = $"{tag}-{name}".ToUpperInvariant(),
            Email = $"{tag}-{name.ToLowerInvariant()}@example.com",
            NormalizedEmail = $"{tag}-{name.ToLowerInvariant()}@example.com".ToUpperInvariant(),
            FullName = $"User {name}",
            EmailConfirmed = true,
            LockoutEnabled = true,
            SecurityStamp = Guid.NewGuid().ToString("D")
        };

        // Seed out of alphabetical order with mixed casing ("Beta" would sort before "alpha" under ordinal UserName sort).
        await SeedAsync(
            MakeMixedCaseUser("charlie"),
            MakeMixedCaseUser("Beta"),
            MakeMixedCaseUser("alpha"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserListService service = sp.GetRequiredService<IUserListService>();

            ListResult<UserListItem> page1 =
                await service.GetUsersAsync(new ListQuery(tag, Pagination.From(1, 2)));
            ListResult<UserListItem> page2 =
                await service.GetUsersAsync(new ListQuery(tag, Pagination.From(2, 2)));

            Assert.Equal(3, page1.TotalCount);
            Assert.Equal(3, page2.TotalCount);
            Assert.Equal([$"{tag}-alpha", $"{tag}-Beta"], page1.Items.Select(u => u.UserName).ToArray());
            Assert.Equal([$"{tag}-charlie"], page2.Items.Select(u => u.UserName).ToArray());

            // Also verify the same case-insensitive ordering on the unfiltered directory query.
            ListResult<UserListItem> unfiltered =
                await service.GetUsersAsync(new ListQuery(null, Pagination.From(1, 100)));
            string[] matchingUnfiltered = unfiltered.Items
                .Where(u => u.UserName.StartsWith($"{tag}-", StringComparison.Ordinal))
                .Select(u => u.UserName)
                .ToArray();
            Assert.Equal([$"{tag}-alpha", $"{tag}-Beta", $"{tag}-charlie"], matchingUnfiltered);
        });
    }

    [Fact]
    public async Task Should_BreakTiesDeterministicallyByIdAcrossPages_When_GetUsersWithEqualNormalizedUserName()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser MakeNullNormalizedUser(string idSuffix) => new()
        {
            Id = $"{tag}-id-{idSuffix}",
            UserName = null,
            NormalizedUserName = null,
            Email = $"{tag}-{idSuffix}@example.com",
            NormalizedEmail = $"{tag}-{idSuffix}@example.com".ToUpperInvariant(),
            FullName = $"TieBreaker {tag}",
            EmailConfirmed = true,
            LockoutEnabled = true,
            SecurityStamp = Guid.NewGuid().ToString("D")
        };

        // Insert out of Id order; all three have null NormalizedUserName so ordering must fall back to Id ascending.
        await SeedAsync(
            MakeNullNormalizedUser("c"),
            MakeNullNormalizedUser("a"),
            MakeNullNormalizedUser("b"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserListService service = sp.GetRequiredService<IUserListService>();

            ListResult<UserListItem> page1 =
                await service.GetUsersAsync(new ListQuery(tag, Pagination.From(1, 2)));
            ListResult<UserListItem> page2 =
                await service.GetUsersAsync(new ListQuery(tag, Pagination.From(2, 2)));

            Assert.Equal(3, page1.TotalCount);
            Assert.Equal(3, page2.TotalCount);
            Assert.Equal([$"{tag}-id-a", $"{tag}-id-b"], page1.Items.Select(u => u.Id.Value).ToArray());
            Assert.Equal([$"{tag}-id-c"], page2.Items.Select(u => u.Id.Value).ToArray());

            // Unfiltered queries apply NormalizedUserName != null for filtered index eligibility on SQL Server,
            // so rows with null NormalizedUserName are excluded when no filter is active.
            ListResult<UserListItem> unfiltered =
                await service.GetUsersAsync(new ListQuery(null, Pagination.From(1, 100)));
            Assert.DoesNotContain(unfiltered.Items, u => u.Id.Value.StartsWith($"{tag}-id-", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task Should_UseUserNameIndexWithoutFullTableSort_When_GetUsersWithUnfilteredQuery()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext db = sp.GetRequiredService<ApplicationDbContext>();
            await using var connection = SqlitePlanDatabase.Snapshot(db.Database.GetDbConnection());

            var capture = new SqlCaptureInterceptor();
            DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite(connection)
                .AddInterceptors(capture)
                .Options;

            await using var interceptedDb = new ApplicationDbContext(options);
            var store = new EfIdentityUserAdministrationStore(
                interceptedDb,
                sp.GetRequiredService<UserManager<ApplicationUser>>(),
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            await store.GetUsersAsync(new ListQuery(null, Pagination.From(1, 20)));

            (string sql, IReadOnlyList<(string Name, object? Value)> parameters) =
                Assert.Single(capture.Commands, c => c.Sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase));

            await using DbCommand explainCommand = connection.CreateCommand();
            explainCommand.CommandText = $"EXPLAIN QUERY PLAN {sql}";
            foreach ((string name, object? value) in parameters)
            {
                DbParameter parameter = explainCommand.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value ?? DBNull.Value;
                explainCommand.Parameters.Add(parameter);
            }

            List<string> planLines = [];
            await using DbDataReader reader = await explainCommand.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                planLines.Add(reader.GetString(3));
            }

            Assert.Contains(planLines, line => line.Contains("UserNameIndex", StringComparison.Ordinal));
            Assert.DoesNotContain(planLines,
                line => line.Contains("USE TEMP B-TREE FOR ORDER BY", StringComparison.Ordinal));
        });
    }

    /// <summary>
    ///     Verifies case-insensitive prefix matching on <see cref="ApplicationUser.FullName" /> via
    ///     <see cref="ApplicationUser.NormalizedFullName" /> and documents that mid-string substrings
    ///     are excluded so B-tree index seeks remain eligible.
    /// </summary>
    [Fact]
    public async Task Should_MatchFullNamePrefixIgnoringCaseAndExcludeMidStringMatches_When_FilteringUsers()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApplicationUser target = MakeUser(tag, "fullname-target");
        target.FullName = $"  {tag} Alice Wonderland  ";
        ApplicationUser other = MakeUser(tag, "fullname-other");
        other.FullName = $"{tag} Bob Builder";

        await SeedAsync(target, other);

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext db = sp.GetRequiredService<ApplicationDbContext>();
            ApplicationUser persisted = await db.Users.SingleAsync(u => u.Id == target.Id);
            Assert.Equal($"{tag} Alice Wonderland".ToUpperInvariant(), persisted.NormalizedFullName);

            IUserListService service = sp.GetRequiredService<IUserListService>();

            ListResult<UserListItem> prefixResult = await service.GetUsersAsync(
                new ListQuery($"{tag.ToLowerInvariant()} alice", Pagination.From(1, 10)));
            UserListItem item = Assert.Single(prefixResult.Items);
            Assert.Equal(target.Id, item.Id.Value);

            ListResult<UserListItem> midStringResult = await service.GetUsersAsync(
                new ListQuery("wonderland", Pagination.From(1, 10)));
            Assert.DoesNotContain(midStringResult.Items, u => u.Id.Value == target.Id);
        });
    }

    [Fact]
    public async Task Should_UseIndexedPrefixSeeksWithoutUpperOrLeadingWildcard_When_GetUsersWithFilteredQuery()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext db = sp.GetRequiredService<ApplicationDbContext>();
            await using var connection = SqlitePlanDatabase.Snapshot(db.Database.GetDbConnection());

            var capture = new SqlCaptureInterceptor();
            DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite(connection)
                .AddInterceptors(capture)
                .Options;

            await using var interceptedDb = new ApplicationDbContext(options);
            var store = new EfIdentityUserAdministrationStore(
                interceptedDb,
                sp.GetRequiredService<UserManager<ApplicationUser>>(),
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            await store.GetUsersAsync(new ListQuery("alice", Pagination.From(1, 20)));

            Assert.Equal(2, capture.Commands.Count);

            foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in capture.Commands)
            {
                Assert.DoesNotContain("UPPER(", sql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("NormalizedFullName", sql, StringComparison.Ordinal);

                foreach ((string _, object? value) in parameters)
                {
                    if (value is string s && s.Contains('%'))
                    {
                        Assert.False(s.StartsWith('%'),
                            $"Leading-wildcard LIKE pattern '{s}' defeats B-tree index seeks. SQL: {sql}");
                        Assert.EndsWith("%", s, StringComparison.Ordinal);
                    }
                }

                List<string> planLines = await ExplainQueryPlanWithLiteralLikeAsync(connection, sql, parameters);
                Assert.Contains(planLines, line => line.Contains("UserNameIndex", StringComparison.Ordinal));
                Assert.Contains(planLines, line => line.Contains("EmailIndex", StringComparison.Ordinal));
                Assert.Contains(planLines, line => line.Contains("FullNameIndex", StringComparison.Ordinal));
                Assert.DoesNotContain(planLines, line =>
                    line.StartsWith("SCAN ", StringComparison.OrdinalIgnoreCase));
            }
        });
    }

    private static async Task<List<string>> ExplainQueryPlanWithLiteralLikeAsync(
        DbConnection connection,
        string sql,
        IReadOnlyList<(string Name, object? Value)> parameters)
    {
        string explainSql = sql;
        var remainingParameters = new List<(string Name, object? Value)>();

        foreach ((string name, object? value) in parameters)
        {
            if (value is string s && Regex.IsMatch(explainSql, $@"\bLIKE\s+{Regex.Escape(name)}\b",
                    RegexOptions.IgnoreCase))
            {
                string escapedLiteral = $"'{s.Replace("'", "''", StringComparison.Ordinal)}'";
                explainSql = Regex.Replace(explainSql, $@"\bLIKE\s+{Regex.Escape(name)}\b",
                    $"LIKE {escapedLiteral}", RegexOptions.IgnoreCase);
            }
            else
            {
                remainingParameters.Add((name, value));
            }
        }

        await using (DbCommand pragmaOn = connection.CreateCommand())
        {
            pragmaOn.CommandText = "PRAGMA case_sensitive_like = ON;";
            await pragmaOn.ExecuteNonQueryAsync();
        }

        try
        {
            await using DbCommand explainCommand = connection.CreateCommand();
            explainCommand.CommandText = $"EXPLAIN QUERY PLAN {explainSql}";
            foreach ((string name, object? value) in remainingParameters)
            {
                DbParameter parameter = explainCommand.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value ?? DBNull.Value;
                explainCommand.Parameters.Add(parameter);
            }

            List<string> planLines = [];
            await using DbDataReader reader = await explainCommand.ExecuteReaderAsync();
            while (await reader.ReadAsync()) planLines.Add(reader.GetString(3));
            return planLines;
        }
        finally
        {
            await using DbCommand pragmaOff = connection.CreateCommand();
            pragmaOff.CommandText = "PRAGMA case_sensitive_like = OFF;";
            await pragmaOff.ExecuteNonQueryAsync();
        }
    }

    private sealed class SqlCaptureInterceptor : DbCommandInterceptor
    {
        public List<(string Sql, IReadOnlyList<(string Name, object? Value)> Parameters)> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            var parameters = command.Parameters
                .Cast<DbParameter>()
                .Select(p => (p.ParameterName, p.Value))
                .ToArray();
            Commands.Add((command.CommandText, parameters));
            return ValueTask.FromResult(result);
        }
    }
}