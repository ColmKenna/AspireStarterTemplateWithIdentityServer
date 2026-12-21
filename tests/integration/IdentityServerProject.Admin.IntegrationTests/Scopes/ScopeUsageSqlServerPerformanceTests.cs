using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Scopes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace IdentityServerProject.Admin.IntegrationTests.Scopes;

[Collection(Task02SqlServerCollection.Name)]
public sealed class ScopeUsageSqlServerPerformanceTests(Task02SqlServerFactory factory, ITestOutputHelper output)
{
    private const string BaselineMigrationId = "20260812232901_InitialDuendeConfiguration";
    private const string ScopeIndexName = "IX_ClientScopes_Scope";
    private const int ClientCount = 200;
    private const int ScopesPerClient = 100;
    private static readonly XNamespace ShowPlanNs = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    private readonly ITestOutputHelper _output = output;

    [Fact]
    public async Task Should_UseIndexSeekWithoutClientsJoinAndReduceLogicalReads_When_GetClientReferenceCountsAfterScopeIndexMigration()
    {
        string databaseName = $"ScopeUsageIndexPerf_{Guid.NewGuid():N}";
        string connectionString = factory.BuildConnectionString(databaseName);

        using ServiceProvider configurationProvider = new ServiceCollection()
            .AddSingleton(new ConfigurationStoreOptions())
            .BuildServiceProvider();

        DbContextOptions<ConfigurationDbContext> migrationOptions =
            new DbContextOptionsBuilder<ConfigurationDbContext>()
                .UseApplicationServiceProvider(configurationProvider)
                .UseSqlServer(connectionString, sql => sql.MigrationsAssembly(typeof(Program).Assembly.FullName))
                .Options;

        await using var migrationContext = new ConfigurationDbContext(migrationOptions);
        try
        {
            await migrationContext.GetService<IMigrator>().MigrateAsync(BaselineMigrationId);
            string[] targetScopes = await BulkSeedClientScopesAsync(migrationContext, connectionString);
            await UpdateStatisticsAsync(connectionString);

            var scopeSet = ScopeSet.FromStrings(targetScopes);

            MeasurementResult before = await MeasureLegacyQueryAsync(
                connectionString,
                configurationProvider,
                scopeSet);

            await migrationContext.Database.MigrateAsync();
            Assert.Empty(await migrationContext.Database.GetPendingMigrationsAsync());
            await UpdateStatisticsAsync(connectionString);

            MeasurementResult after = await MeasureOptimizedServiceAsync(
                connectionString,
                configurationProvider,
                scopeSet);

            _output.WriteLine($"Seeded ClientScopes rows: {ClientCount * ScopesPerClient} ({ClientCount} clients x {ScopesPerClient} scopes)");
            _output.WriteLine(
                $"BEFORE (baseline + Clients join): logicalReads={before.TotalLogicalReads}, elapsedMs={before.ElapsedMilliseconds:F2}, seeksScopeIndex={before.SeeksScopeIndex}, touchesClientsTable={before.TouchesClientsTable}");
            _output.WriteLine(
                $"AFTER  (IX_ClientScopes_Scope + direct query): logicalReads={after.TotalLogicalReads}, elapsedMs={after.ElapsedMilliseconds:F2}, seeksScopeIndex={after.SeeksScopeIndex}, touchesClientsTable={after.TouchesClientsTable}");

            foreach (string scope in targetScopes)
            {
                ScopeName scopeName = ScopeName.Create(scope);
                Assert.Equal(before.Counts[scopeName], after.Counts[scopeName]);
            }

            Assert.Equal(3, after.Counts[ScopeName.Create(targetScopes[0])]);
            Assert.Equal(2, after.Counts[ScopeName.Create(targetScopes[1])]);
            Assert.Equal(0, after.Counts[ScopeName.Create(targetScopes[2])]);

            Assert.False(before.SeeksScopeIndex);
            Assert.True(before.TouchesClientsTable,
                $"Expected legacy query plan to reference Clients table. Plan XML:\n{before.ShowPlanXml}");

            Assert.True(after.SeeksScopeIndex,
                $"Expected SQL Server plan to perform an Index Seek on {ScopeIndexName}. Plan XML:\n{after.ShowPlanXml}");
            Assert.False(after.TouchesClientsTable,
                $"Expected optimized query plan to omit Clients table. Plan XML:\n{after.ShowPlanXml}");
            Assert.True(
                after.TotalLogicalReads < before.TotalLogicalReads,
                $"Expected logical reads to drop after migration (before={before.TotalLogicalReads}, after={after.TotalLogicalReads}).");
        }
        finally
        {
            await migrationContext.Database.EnsureDeletedAsync();
        }
    }

    private static async Task<string[]> BulkSeedClientScopesAsync(
        ConfigurationDbContext db,
        string connectionString)
    {
        const string hotScopeA = "target.scope.alpha";
        const string hotScopeB = "target.scope.beta";
        const string unusedScope = "target.scope.unused";

        var clients = new List<Duende.IdentityServer.EntityFramework.Entities.Client>(ClientCount);
        for (int c = 0; c < ClientCount; c++)
        {
            clients.Add(new Duende.IdentityServer.EntityFramework.Entities.Client
            {
                ClientId = $"perf-client-{c:D4}",
                ClientName = $"Perf Client {c:D4}",
                ProtocolType = "oidc",
                Enabled = true
            });
        }

        db.Clients.AddRange(clients);
        await db.SaveChangesAsync();
        List<int> clientIds = clients.Select(c => c.Id).ToList();

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        using var scopeTable = new DataTable();
        scopeTable.Columns.Add("Scope", typeof(string));
        scopeTable.Columns.Add("ClientId", typeof(int));

        using var bulkCopy = new SqlBulkCopy(connection)
        {
            DestinationTableName = "dbo.ClientScopes",
            BatchSize = 2000,
            BulkCopyTimeout = 300
        };
        bulkCopy.ColumnMappings.Add("Scope", "Scope");
        bulkCopy.ColumnMappings.Add("ClientId", "ClientId");

        for (int c = 0; c < clientIds.Count; c++)
        {
            int dbClientId = clientIds[c];
            for (int s = 0; s < ScopesPerClient; s++)
            {
                string scope = (c, s) switch
                {
                    (0 or 50 or 150, 0) => hotScopeA,
                    (10 or 110, 0) => hotScopeB,
                    _ => $"bulk.scope.c{c:D4}.s{s:D4}"
                };
                scopeTable.Rows.Add(scope, dbClientId);
            }

            if (scopeTable.Rows.Count >= 2000)
            {
                await bulkCopy.WriteToServerAsync(scopeTable);
                scopeTable.Clear();
            }
        }

        if (scopeTable.Rows.Count > 0)
            await bulkCopy.WriteToServerAsync(scopeTable);

        return [hotScopeA, hotScopeB, unusedScope];
    }

    private static async Task UpdateStatisticsAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "UPDATE STATISTICS dbo.ClientScopes WITH FULLSCAN; UPDATE STATISTICS dbo.Clients WITH FULLSCAN;",
            connection)
        {
            CommandTimeout = 180
        };
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<MeasurementResult> MeasureLegacyQueryAsync(
        string connectionString,
        ServiceProvider configurationProvider,
        ScopeSet scopeSet)
    {
        return await MeasureAsync(
            connectionString,
            configurationProvider,
            async db =>
            {
                IReadOnlyList<string> names = scopeSet.ToValues();
                Dictionary<string, int> counts = await db.Clients
                    .SelectMany(c => c.AllowedScopes)
                    .Where(cs => names.Contains(cs.Scope))
                    .GroupBy(cs => cs.Scope)
                    .Select(g => new { Scope = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.Scope, x => x.Count);

                return new ScopeUsageCounts(names.Select(name =>
                    new KeyValuePair<ScopeName, int>(ScopeName.Create(name), counts.GetValueOrDefault(name, 0))));
            });
    }

    private static async Task<MeasurementResult> MeasureOptimizedServiceAsync(
        string connectionString,
        ServiceProvider configurationProvider,
        ScopeSet scopeSet)
    {
        return await MeasureAsync(
            connectionString,
            configurationProvider,
            db => new ScopeUsageService(db).GetClientReferenceCountsAsync(scopeSet));
    }

    private static async Task<MeasurementResult> MeasureAsync(
        string connectionString,
        ServiceProvider configurationProvider,
        Func<ConfigurationDbContext, Task<ScopeUsageCounts>> executeAsync)
    {
        var capturedCommands = new List<CapturedSqlCommand>();
        var interceptor = new SqlCaptureInterceptor(capturedCommands);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        DbContextOptions<ConfigurationDbContext> options =
            new DbContextOptionsBuilder<ConfigurationDbContext>()
                .UseApplicationServiceProvider(configurationProvider)
                .UseSqlServer(connection)
                .AddInterceptors(interceptor)
                .Options;

        await using var db = new ConfigurationDbContext(options);

        var stopwatch = Stopwatch.StartNew();
        ScopeUsageCounts counts = await executeAsync(db);
        stopwatch.Stop();

        CapturedSqlCommand captured = Assert.Single(capturedCommands);
        long logicalReads = await MeasureLogicalReadsAsync(connectionString, captured);
        string showPlanXml = await CaptureShowPlanXmlAsync(connectionString, captured);
        XDocument planDoc = XDocument.Parse(showPlanXml);

        bool seeksScopeIndex = planDoc.Descendants(ShowPlanNs + "RelOp").Any(op =>
            string.Equals((string?)op.Attribute("PhysicalOp"), "Index Seek", StringComparison.OrdinalIgnoreCase)
            && op.Descendants(ShowPlanNs + "Object").Any(obj =>
                string.Equals((string?)obj.Attribute("Index"), $"[{ScopeIndexName}]",
                    StringComparison.OrdinalIgnoreCase)));

        bool touchesClientsTable = planDoc.Descendants(ShowPlanNs + "Object").Any(obj =>
            string.Equals((string?)obj.Attribute("Table"), "[Clients]", StringComparison.OrdinalIgnoreCase));

        return new MeasurementResult(
            counts,
            logicalReads,
            stopwatch.Elapsed.TotalMilliseconds,
            showPlanXml,
            seeksScopeIndex,
            touchesClientsTable);
    }

    private static async Task<long> MeasureLogicalReadsAsync(
        string connectionString,
        CapturedSqlCommand captured)
    {
        var statsBuilder = new SqlConnectionStringBuilder(connectionString)
        {
            MultipleActiveResultSets = false
        };

        var infoMessages = new List<string>();
        await using var connection = new SqlConnection(statsBuilder.ConnectionString);
        connection.InfoMessage += (_, args) => infoMessages.Add(args.Message);
        await connection.OpenAsync();

        await using (var statsOn = new SqlCommand("SET STATISTICS IO, TIME ON;", connection))
            await statsOn.ExecuteNonQueryAsync();

        await using var queryCommand = new SqlCommand(captured.CommandText, connection);
        foreach (CapturedSqlParameter parameter in captured.Parameters)
            queryCommand.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);

        await using SqlDataReader reader = await queryCommand.ExecuteReaderAsync();
        do
        {
            while (await reader.ReadAsync())
            {
            }
        } while (await reader.NextResultAsync());

        return ParseLogicalReads(infoMessages).Sum();
    }

    private static async Task<string> CaptureShowPlanXmlAsync(
        string connectionString,
        CapturedSqlCommand captured)
    {
        var showPlanBuilder = new SqlConnectionStringBuilder(connectionString)
        {
            MultipleActiveResultSets = false
        };

        await using var connection = new SqlConnection(showPlanBuilder.ConnectionString);
        await connection.OpenAsync();

        var declarations = new List<string>();
        foreach (CapturedSqlParameter parameter in captured.Parameters)
        {
            string name = parameter.Name.StartsWith('@') ? parameter.Name : $"@{parameter.Name}";
            string declaration = parameter.Value switch
            {
                int i => $"DECLARE {name} int = {i};",
                long l => $"DECLARE {name} bigint = {l};",
                string s => $"DECLARE {name} nvarchar(max) = N'{s.Replace("'", "''", StringComparison.Ordinal)}';",
                null or DBNull => $"DECLARE {name} nvarchar(max) = NULL;",
                _ => throw new NotSupportedException(
                    $"Unsupported parameter type {parameter.Value.GetType().Name} for SHOWPLAN_XML capture.")
            };
            declarations.Add(declaration);
        }

        string batchSql = declarations.Count > 0
            ? $"{string.Join(Environment.NewLine, declarations)}{Environment.NewLine}{captured.CommandText}"
            : captured.CommandText;

        await using (var enableShowPlan = new SqlCommand("SET SHOWPLAN_XML ON;", connection))
            await enableShowPlan.ExecuteNonQueryAsync();

        try
        {
            await using var queryCommand = new SqlCommand(batchSql, connection);
            await using SqlDataReader reader = await queryCommand.ExecuteReaderAsync();
            do
            {
                while (await reader.ReadAsync())
                {
                    string? xml = reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0));
                    if (!string.IsNullOrWhiteSpace(xml) && xml.Contains("<ShowPlanXML", StringComparison.Ordinal))
                        return xml;
                }
            } while (await reader.NextResultAsync());

            return string.Empty;
        }
        finally
        {
            await using var disableShowPlan = new SqlCommand("SET SHOWPLAN_XML OFF;", connection);
            await disableShowPlan.ExecuteNonQueryAsync();
        }
    }

    private static List<long> ParseLogicalReads(IEnumerable<string> messages)
    {
        var results = new List<long>();
        foreach (string message in messages)
        {
            Match match = Regex.Match(
                message,
                @"Table '(?:ClientScopes|Clients)'\..*?logical reads (\d+)",
                RegexOptions.IgnoreCase);
            if (match.Success && long.TryParse(match.Groups[1].Value, out long reads))
                results.Add(reads);
        }

        return results;
    }

    private sealed record CapturedSqlParameter(string Name, object? Value);

    private sealed record CapturedSqlCommand(string CommandText, IReadOnlyList<CapturedSqlParameter> Parameters);

    private sealed record MeasurementResult(
        ScopeUsageCounts Counts,
        long TotalLogicalReads,
        double ElapsedMilliseconds,
        string ShowPlanXml,
        bool SeeksScopeIndex,
        bool TouchesClientsTable);

    private sealed class SqlCaptureInterceptor(List<CapturedSqlCommand> commands) : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Capture(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Capture(command);
            return ValueTask.FromResult(result);
        }

        private void Capture(DbCommand command)
        {
            var parameters = new List<CapturedSqlParameter>();
            foreach (DbParameter parameter in command.Parameters)
                parameters.Add(new CapturedSqlParameter(parameter.ParameterName, parameter.Value));

            commands.Add(new CapturedSqlCommand(command.CommandText, parameters));
        }
    }
}
