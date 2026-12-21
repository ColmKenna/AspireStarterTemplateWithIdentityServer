using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject.Data;
using IdentityServerProject.Data.Adapters;
using IdentityServerProject.Services.ApiScopes;
using IdentityServerProject.Services.Apis;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.IdentityResources;
using IdentityServerProject.Services.Roles;
using IdentityServerProject.Services.Scopes;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

[Collection(Task02SqlServerCollection.Name)]
public sealed class AdminListPrefixSeekSqlServerPerformanceTests(
    Task02SqlServerFactory factory,
    ITestOutputHelper output)
{
    private const string PreDisplayNameIndexMigrationId = "20261218220026_AddClientScopesScopeIndex";
    private const int SeedRowCount = 500;
    private static readonly XNamespace ShowPlanNs = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
    private static readonly Regex LogicalReadsRegex =
        new(@"logical reads (\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly ITestOutputHelper _output = output;

    [Fact]
    public async Task Should_ApplyAndRollbackDisplayNameIndexesCleanly_When_MigratingConfigurationDbContext()
    {
        string databaseName = $"DisplayNameIdxMig_{Guid.NewGuid():N}";
        string connectionString = factory.BuildConnectionString(databaseName);

        using ServiceProvider configurationProvider = new ServiceCollection()
            .AddSingleton(new ConfigurationStoreOptions())
            .BuildServiceProvider();

        DbContextOptions<ConfigurationDbContext> options = new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseApplicationServiceProvider(configurationProvider)
            .UseSqlServer(connectionString, sql => sql.MigrationsAssembly(typeof(Program).Assembly.FullName))
            .Options;

        await using var db = new ConfigurationDbContext(options);
        try
        {
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(4, await CountDisplayNameIndexesAsync(connectionString));

            await db.GetService<IMigrator>().MigrateAsync(PreDisplayNameIndexMigrationId);
            Assert.Equal(0, await CountDisplayNameIndexesAsync(connectionString));

            await db.Database.MigrateAsync();
            Assert.Equal(4, await CountDisplayNameIndexesAsync(connectionString));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task Should_UseBTreeSeeksAndReduceLogicalReads_When_FilteringAllFiveAdminListsWithPrefixPatterns()
    {
        string configDbName = $"AdminPrefixPerfCfg_{Guid.NewGuid():N}";
        string identityDbName = $"AdminPrefixPerfId_{Guid.NewGuid():N}";
        string configConnectionString = factory.BuildConnectionString(configDbName);
        string identityConnectionString = factory.BuildConnectionString(identityDbName);

        using ServiceProvider configurationProvider = new ServiceCollection()
            .AddSingleton(new ConfigurationStoreOptions())
            .BuildServiceProvider();

        DbContextOptions<ConfigurationDbContext> configOptions = new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseApplicationServiceProvider(configurationProvider)
            .UseSqlServer(configConnectionString, sql => sql.MigrationsAssembly(typeof(Program).Assembly.FullName))
            .Options;

        DbContextOptions<ApplicationDbContext> identityOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(identityConnectionString, sql => sql.MigrationsAssembly(typeof(Program).Assembly.FullName))
            .Options;

        await using var configDb = new ConfigurationDbContext(configOptions);
        await using var identityDb = new ApplicationDbContext(identityOptions);

        try
        {
            await configDb.GetService<IMigrator>().MigrateAsync(PreDisplayNameIndexMigrationId);
            await identityDb.Database.MigrateAsync();

            await SeedConfigurationTablesAsync(configDb);
            await SeedRolesAsync(identityDb);
            await UpdateStatisticsAsync(configConnectionString);
            await UpdateStatisticsAsync(identityConnectionString);

            // BEFORE: leading-wildcard patterns on baseline schema (no display-name indexes)
            BenchmarkMeasurement clientsBefore = await MeasureLeadingWildcardAsync(
                configConnectionString,
                countSql: "SELECT COUNT(*) FROM [Clients] AS [c] WHERE ([c].[ClientName] IS NOT NULL AND [c].[ClientName] LIKE N'%target-prefix%') OR [c].[ClientId] LIKE N'%target-prefix%'",
                pageSql: "SELECT [c].[ClientId], [c].[ClientName], [c].[Enabled] FROM [Clients] AS [c] WHERE ([c].[ClientName] IS NOT NULL AND [c].[ClientName] LIKE N'%target-prefix%') OR [c].[ClientId] LIKE N'%target-prefix%' ORDER BY [c].[ClientName], [c].[ClientId] OFFSET 0 ROWS FETCH NEXT 20 ROWS ONLY");

            BenchmarkMeasurement apisBefore = await MeasureLeadingWildcardAsync(
                configConnectionString,
                countSql: "SELECT COUNT(*) FROM [ApiResources] AS [a] WHERE [a].[Name] LIKE N'%target-prefix%' OR ([a].[DisplayName] IS NOT NULL AND [a].[DisplayName] LIKE N'%target-prefix%')",
                pageSql: "SELECT [a].[Name], [a].[DisplayName], [a].[Enabled] FROM [ApiResources] AS [a] WHERE [a].[Name] LIKE N'%target-prefix%' OR ([a].[DisplayName] IS NOT NULL AND [a].[DisplayName] LIKE N'%target-prefix%') ORDER BY [a].[Name], [a].[DisplayName] OFFSET 0 ROWS FETCH NEXT 20 ROWS ONLY");

            BenchmarkMeasurement scopesBefore = await MeasureLeadingWildcardAsync(
                configConnectionString,
                countSql: "SELECT COUNT(*) FROM [ApiScopes] AS [a] WHERE [a].[Name] LIKE N'%target-prefix%' OR ([a].[DisplayName] IS NOT NULL AND [a].[DisplayName] LIKE N'%target-prefix%')",
                pageSql: "SELECT [a].[Name], [a].[DisplayName], [a].[Enabled] FROM [ApiScopes] AS [a] WHERE [a].[Name] LIKE N'%target-prefix%' OR ([a].[DisplayName] IS NOT NULL AND [a].[DisplayName] LIKE N'%target-prefix%') ORDER BY [a].[Name], [a].[DisplayName] OFFSET 0 ROWS FETCH NEXT 20 ROWS ONLY");

            BenchmarkMeasurement identityResourcesBefore = await MeasureLeadingWildcardAsync(
                configConnectionString,
                countSql: "SELECT COUNT(*) FROM [IdentityResources] AS [i] WHERE [i].[Name] LIKE N'%target-prefix%' OR ([i].[DisplayName] IS NOT NULL AND [i].[DisplayName] LIKE N'%target-prefix%')",
                pageSql: "SELECT [i].[Name], [i].[DisplayName], [i].[Enabled] FROM [IdentityResources] AS [i] WHERE [i].[Name] LIKE N'%target-prefix%' OR ([i].[DisplayName] IS NOT NULL AND [i].[DisplayName] LIKE N'%target-prefix%') ORDER BY [i].[Name], [i].[DisplayName] OFFSET 0 ROWS FETCH NEXT 20 ROWS ONLY");

            BenchmarkMeasurement rolesBefore = await MeasureLeadingWildcardAsync(
                identityConnectionString,
                countSql: "SELECT COUNT(*) FROM [AspNetRoles] AS [a] WHERE [a].[NormalizedName] IS NOT NULL AND [a].[NormalizedName] LIKE N'%TARGET-PREFIX%'",
                pageSql: "SELECT [a].[Id], [a].[Name] FROM [AspNetRoles] AS [a] WHERE [a].[NormalizedName] IS NOT NULL AND [a].[NormalizedName] LIKE N'%TARGET-PREFIX%' ORDER BY [a].[Name] OFFSET 0 ROWS FETCH NEXT 20 ROWS ONLY");

            // Apply display-name index migration
            await configDb.Database.MigrateAsync();
            Assert.Empty(await configDb.Database.GetPendingMigrationsAsync());
            await UpdateStatisticsAsync(configConnectionString);

            // AFTER: actual service queries (prefix LIKE + display-name indexes + existing unique indexes)
            BenchmarkMeasurement clientsAfter = await MeasureCapturedServiceAsync(
                configConnectionString,
                async () =>
                {
                    var capture = new ListQuerySqlCaptureInterceptor();
                    DbContextOptions<ConfigurationDbContext> intercepted = new DbContextOptionsBuilder<ConfigurationDbContext>()
                        .UseApplicationServiceProvider(configurationProvider)
                        .UseSqlServer(configConnectionString)
                        .AddInterceptors(capture)
                        .Options;
                    await using var db = new ConfigurationDbContext(intercepted);
                    var service = new ClientListService(db);
                    ListResult<ClientListItem> result = await service.GetClientsAsync(new ListQuery("target-prefix", Pagination.From(1, 20)));
                    Assert.Equal(2, result.TotalCount);
                    return capture.Commands.Take(2).ToList();
                },
                expectedSeekIndexes: ["IX_Clients_ClientId", "IX_Clients_ClientName"]);

            BenchmarkMeasurement apisAfter = await MeasureCapturedServiceAsync(
                configConnectionString,
                async () =>
                {
                    var capture = new ListQuerySqlCaptureInterceptor();
                    DbContextOptions<ConfigurationDbContext> intercepted = new DbContextOptionsBuilder<ConfigurationDbContext>()
                        .UseApplicationServiceProvider(configurationProvider)
                        .UseSqlServer(configConnectionString)
                        .AddInterceptors(capture)
                        .Options;
                    await using var db = new ConfigurationDbContext(intercepted);
                    var service = new ApiResourceListService(db);
                    ListResult<ApiResourceListItem> result = await service.GetApiResourcesAsync(new ListQuery("target-prefix", Pagination.From(1, 20)));
                    Assert.Equal(2, result.TotalCount);
                    return capture.Commands.Take(2).ToList();
                },
                expectedSeekIndexes: ["IX_ApiResources_Name", "IX_ApiResources_DisplayName"]);

            BenchmarkMeasurement scopesAfter = await MeasureCapturedServiceAsync(
                configConnectionString,
                async () =>
                {
                    var capture = new ListQuerySqlCaptureInterceptor();
                    DbContextOptions<ConfigurationDbContext> intercepted = new DbContextOptionsBuilder<ConfigurationDbContext>()
                        .UseApplicationServiceProvider(configurationProvider)
                        .UseSqlServer(configConnectionString)
                        .AddInterceptors(capture)
                        .Options;
                    await using var db = new ConfigurationDbContext(intercepted);
                    var service = new ApiScopeListService(
                        db,
                        new ScopeUsageService(db),
                        new NoOpAuditWriter(),
                        new NoOpCacheInvalidator());
                    ListResult<ApiScopeListItem> result = await service.GetApiScopesAsync(new ListQuery("target-prefix", Pagination.From(1, 20)));
                    Assert.Equal(2, result.TotalCount);
                    return capture.Commands.Take(2).ToList();
                },
                expectedSeekIndexes: ["IX_ApiScopes_Name", "IX_ApiScopes_DisplayName"]);

            BenchmarkMeasurement identityResourcesAfter = await MeasureCapturedServiceAsync(
                configConnectionString,
                async () =>
                {
                    var capture = new ListQuerySqlCaptureInterceptor();
                    DbContextOptions<ConfigurationDbContext> intercepted = new DbContextOptionsBuilder<ConfigurationDbContext>()
                        .UseApplicationServiceProvider(configurationProvider)
                        .UseSqlServer(configConnectionString)
                        .AddInterceptors(capture)
                        .Options;
                    await using var db = new ConfigurationDbContext(intercepted);
                    var service = new IdentityResourceListService(
                        db,
                        new ScopeUsageService(db),
                        new NoOpAuditWriter(),
                        new NoOpCacheInvalidator());
                    ListResult<IdentityResourceListItem> result = await service.GetIdentityResourcesAsync(new ListQuery("target-prefix", Pagination.From(1, 20)));
                    Assert.Equal(2, result.TotalCount);
                    return capture.Commands.Take(2).ToList();
                },
                expectedSeekIndexes: ["IX_IdentityResources_Name", "IX_IdentityResources_DisplayName"]);

            BenchmarkMeasurement rolesAfter = await MeasureCapturedServiceAsync(
                identityConnectionString,
                async () =>
                {
                    var capture = new ListQuerySqlCaptureInterceptor();
                    DbContextOptions<ApplicationDbContext> intercepted = new DbContextOptionsBuilder<ApplicationDbContext>()
                        .UseSqlServer(identityConnectionString)
                        .AddInterceptors(capture)
                        .Options;
                    await using var db = new ApplicationDbContext(intercepted);
                    var store = new EfRoleAdministrationStore(db, roleManager: null!, userManager: null!);
                    ListResult<RoleListItem> result = await store.GetRolesAsync(new ListQuery("target-prefix", Pagination.From(1, 20)));
                    Assert.Equal(2, result.TotalCount);
                    return capture.Commands.Take(2).ToList();
                },
                expectedSeekIndexes: ["RoleNameIndex"]);

            ReportAndAssert("ClientListService", clientsBefore, clientsAfter);
            ReportAndAssert("ApiResourceListService", apisBefore, apisAfter);
            ReportAndAssert("ApiScopeListService", scopesBefore, scopesAfter);
            ReportAndAssert("IdentityResourceListService", identityResourcesBefore, identityResourcesAfter);
            ReportAndAssert("EfRoleAdministrationStore", rolesBefore, rolesAfter);
        }
        finally
        {
            await configDb.Database.EnsureDeletedAsync();
            await identityDb.Database.EnsureDeletedAsync();
        }
    }

    private void ReportAndAssert(string serviceName, BenchmarkMeasurement before, BenchmarkMeasurement after)
    {
        _output.WriteLine(
            $"{serviceName}: BEFORE logicalReads={before.TotalLogicalReads} ({before.ElapsedMilliseconds:F2} ms) -> AFTER logicalReads={after.TotalLogicalReads} ({after.ElapsedMilliseconds:F2} ms), allExpectedIndexesSeek={after.AllExpectedIndexesSeek}");

        Assert.True(after.AllExpectedIndexesSeek,
            $"{serviceName}: Expected SQL Server SHOWPLAN_XML to seek all expected indexes on count and page queries.\n{after.PlanSummary}");
        Assert.True(after.TotalLogicalReads < before.TotalLogicalReads,
            $"{serviceName}: Expected logical reads to drop after prefix seek + index migration (before={before.TotalLogicalReads}, after={after.TotalLogicalReads}).");
    }

    private static async Task<int> CountDisplayNameIndexesAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var cmd = new SqlCommand(
            """
            SELECT COUNT(*)
            FROM sys.indexes
            WHERE (object_id = OBJECT_ID(N'dbo.Clients') AND name = N'IX_Clients_ClientName')
               OR (object_id = OBJECT_ID(N'dbo.ApiResources') AND name = N'IX_ApiResources_DisplayName')
               OR (object_id = OBJECT_ID(N'dbo.ApiScopes') AND name = N'IX_ApiScopes_DisplayName')
               OR (object_id = OBJECT_ID(N'dbo.IdentityResources') AND name = N'IX_IdentityResources_DisplayName');
            """,
            connection);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    private static async Task SeedConfigurationTablesAsync(ConfigurationDbContext db)
    {
        string filler = new('x', 400);

        for (int i = 0; i < SeedRowCount; i++)
        {
            db.Clients.Add(new Client
            {
                ClientId = $"bulk-client-{i:D4}",
                ClientName = $"Bulk Client Display {i:D4}",
                Description = filler,
                ProtocolType = "oidc",
                Enabled = true
            });
            db.ApiResources.Add(new ApiResource
            {
                Name = $"bulk-api-{i:D4}",
                DisplayName = $"Bulk API Display {i:D4}",
                Description = filler,
                Enabled = true,
                ShowInDiscoveryDocument = true
            });
            db.ApiScopes.Add(new ApiScope
            {
                Name = $"bulk-scope-{i:D4}",
                DisplayName = $"Bulk Scope Display {i:D4}",
                Description = filler,
                Enabled = true,
                ShowInDiscoveryDocument = true
            });
            db.IdentityResources.Add(new IdentityResource
            {
                Name = $"bulk-idres-{i:D4}",
                DisplayName = $"Bulk Identity Display {i:D4}",
                Description = filler,
                Enabled = true,
                ShowInDiscoveryDocument = true
            });
        }

        db.Clients.Add(new Client { ClientId = "target-prefix-client-1", ClientName = "Unrelated Client", Description = filler, ProtocolType = "oidc", Enabled = true });
        db.Clients.Add(new Client { ClientId = "unrelated-client-2", ClientName = "target-prefix Client Display", Description = filler, ProtocolType = "oidc", Enabled = true });

        db.ApiResources.Add(new ApiResource { Name = "target-prefix-api-1", DisplayName = "Unrelated API", Description = filler, Enabled = true, ShowInDiscoveryDocument = true });
        db.ApiResources.Add(new ApiResource { Name = "unrelated-api-2", DisplayName = "target-prefix API Display", Description = filler, Enabled = true, ShowInDiscoveryDocument = true });

        db.ApiScopes.Add(new ApiScope { Name = "target-prefix-scope-1", DisplayName = "Unrelated Scope", Description = filler, Enabled = true, ShowInDiscoveryDocument = true });
        db.ApiScopes.Add(new ApiScope { Name = "unrelated-scope-2", DisplayName = "target-prefix Scope Display", Description = filler, Enabled = true, ShowInDiscoveryDocument = true });

        db.IdentityResources.Add(new IdentityResource { Name = "target-prefix-idres-1", DisplayName = "Unrelated Identity", Description = filler, Enabled = true, ShowInDiscoveryDocument = true });
        db.IdentityResources.Add(new IdentityResource { Name = "unrelated-idres-2", DisplayName = "target-prefix Identity Display", Description = filler, Enabled = true, ShowInDiscoveryDocument = true });

        await db.SaveChangesAsync();
    }

    private static async Task SeedRolesAsync(ApplicationDbContext db)
    {
        for (int i = 0; i < SeedRowCount; i++)
        {
            string name = $"Bulk-Role-{i:D4}";
            db.Roles.Add(new IdentityRole
            {
                Id = Guid.NewGuid().ToString(),
                Name = name,
                NormalizedName = name.ToUpperInvariant(),
                ConcurrencyStamp = Guid.NewGuid().ToString()
            });
        }

        foreach (string name in new[] { "target-prefix-role-1", "target-prefix-role-2" })
        {
            db.Roles.Add(new IdentityRole
            {
                Id = Guid.NewGuid().ToString(),
                Name = name,
                NormalizedName = name.ToUpperInvariant(),
                ConcurrencyStamp = Guid.NewGuid().ToString()
            });
        }

        await db.SaveChangesAsync();
    }

    private static async Task UpdateStatisticsAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var cmd = new SqlCommand("EXEC sp_updatestats;", connection);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<BenchmarkMeasurement> MeasureLeadingWildcardAsync(
        string connectionString,
        string countSql,
        string pageSql)
    {
        long totalReads = 0;
        var sw = Stopwatch.StartNew();

        foreach (string sql in new[] { countSql, pageSql })
            totalReads += await MeasureLogicalReadsAsync(connectionString, sql, []);

        sw.Stop();
        return new BenchmarkMeasurement(totalReads, sw.Elapsed.TotalMilliseconds, AllExpectedIndexesSeek: false, PlanSummary: string.Empty);
    }

    private static async Task<BenchmarkMeasurement> MeasureCapturedServiceAsync(
        string connectionString,
        Func<Task<List<(string Sql, IReadOnlyList<(string Name, object? Value)> Parameters)>>> runService,
        string[] expectedSeekIndexes)
    {
        List<(string Sql, IReadOnlyList<(string Name, object? Value)> Parameters)> commands = await runService();
        Assert.Equal(2, commands.Count);
        ListQuerySqlCaptureInterceptor.AssertAllLikePatternsArePrefixOnly(commands);

        long totalReads = 0;
        bool allSeek = true;
        var planNotes = new List<string>();
        var sw = Stopwatch.StartNew();

        foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in commands)
        {
            string literalSql = InlineLikeParametersForPlan(sql, parameters, out List<(string Name, object? Value)> remaining);
            totalReads += await MeasureLogicalReadsAsync(connectionString, literalSql, remaining);

            XDocument planXml = await GetShowPlanXmlAsync(connectionString, literalSql, remaining);
            foreach (string expectedIndex in expectedSeekIndexes)
            {
                bool seeksIndex = planXml.Descendants(ShowPlanNs + "IndexScan").Any(access =>
                    access.Element(ShowPlanNs + "SeekPredicates") != null &&
                    access.Element(ShowPlanNs + "Object")?.Attribute("Index")?.Value == $"[{expectedIndex}]");
                if (!seeksIndex)
                {
                    allSeek = false;
                    planNotes.Add($"Missing seek on [{expectedIndex}] for SQL:\n{literalSql}\nPlan:\n{planXml}");
                }
            }
        }

        sw.Stop();
        return new BenchmarkMeasurement(totalReads, sw.Elapsed.TotalMilliseconds, allSeek, string.Join("\n", planNotes));
    }

    private static string InlineLikeParametersForPlan(
        string sql,
        IReadOnlyList<(string Name, object? Value)> parameters,
        out List<(string Name, object? Value)> remaining)
    {
        string rewritten = sql;
        remaining = [];

        foreach ((string name, object? value) in parameters)
        {
            if (value is string s && Regex.IsMatch(rewritten, $@"\bLIKE\s+{Regex.Escape(name)}\b", RegexOptions.IgnoreCase))
            {
                string literal = $"N'{s.Replace("'", "''", StringComparison.Ordinal)}'";
                rewritten = Regex.Replace(rewritten, $@"\bLIKE\s+{Regex.Escape(name)}\b", $"LIKE {literal}", RegexOptions.IgnoreCase);
            }
            else
            {
                remaining.Add((name, value));
            }
        }

        return rewritten;
    }

    private static async Task<long> MeasureLogicalReadsAsync(
        string connectionString,
        string sql,
        IReadOnlyList<(string Name, object? Value)> parameters)
    {
        var statsBuilder = new SqlConnectionStringBuilder(connectionString)
        {
            MultipleActiveResultSets = false
        };

        long logicalReads = 0;
        await using var connection = new SqlConnection(statsBuilder.ConnectionString);
        connection.InfoMessage += (_, args) =>
        {
            foreach (Match match in LogicalReadsRegex.Matches(args.Message))
                logicalReads += long.Parse(match.Groups[1].Value);
        };
        await connection.OpenAsync();

        await using (var ioOn = new SqlCommand("SET STATISTICS IO ON;", connection))
            await ioOn.ExecuteNonQueryAsync();

        await using (var cmd = new SqlCommand(sql, connection))
        {
            foreach ((string name, object? value) in parameters)
                cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);

            await using SqlDataReader reader = await cmd.ExecuteReaderAsync();
            do
            {
                while (await reader.ReadAsync())
                {
                    // Drain rows so STATISTICS IO reports full execution cost.
                }
            } while (await reader.NextResultAsync());
        }

        await using (var ioOff = new SqlCommand("SET STATISTICS IO OFF;", connection))
            await ioOff.ExecuteNonQueryAsync();

        return logicalReads;
    }

    private static async Task<XDocument> GetShowPlanXmlAsync(
        string connectionString,
        string sql,
        IReadOnlyList<(string Name, object? Value)> parameters)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        await using (var on = new SqlCommand("SET STATISTICS XML ON;", connection))
            await on.ExecuteNonQueryAsync();

        try
        {
            await using var cmd = new SqlCommand(sql, connection);
            foreach ((string name, object? value) in parameters)
                cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);

            string? xml = null;
            await using SqlDataReader reader = await cmd.ExecuteReaderAsync();
            do
            {
                while (await reader.ReadAsync())
                {
                    if (reader.FieldCount == 1 && !reader.IsDBNull(0) &&
                        reader.GetValue(0) is string candidate &&
                        candidate.Contains("<ShowPlanXML", StringComparison.Ordinal))
                    {
                        xml = candidate;
                    }
                }
            } while (await reader.NextResultAsync());

            Assert.False(string.IsNullOrWhiteSpace(xml), $"Expected ShowPlanXML for SQL:\n{sql}");
            return XDocument.Parse(xml!);
        }
        finally
        {
            await using (var off = new SqlCommand("SET STATISTICS XML OFF;", connection))
                await off.ExecuteNonQueryAsync();
        }
    }

    private sealed record BenchmarkMeasurement(
        long TotalLogicalReads,
        double ElapsedMilliseconds,
        bool AllExpectedIndexesSeek,
        string PlanSummary);

    private sealed class NoOpAuditWriter : IAuditWriter
    {
        public Task WriteAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class NoOpCacheInvalidator : IConfigurationStoreCacheInvalidator
    {
        public Task InvalidateClientAsync(string clientId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task InvalidateResourcesAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task InvalidateCorsOriginsAsync(IEnumerable<string> origins, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
