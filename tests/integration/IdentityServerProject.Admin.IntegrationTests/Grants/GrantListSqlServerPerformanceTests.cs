using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Grants;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace IdentityServerProject.Admin.IntegrationTests.Grants;

[Collection(Task02SqlServerCollection.Name)]
public sealed class GrantListSqlServerPerformanceTests(
    Task02SqlServerFactory factory,
    ITestOutputHelper output)
{
    private const string BaselineMigrationId = "20260812232913_InitialDuendeOperational";
    private const string CoveringIndexName = "IX_PersistedGrants_CreationTime_Covering";
    private const int PayloadLength = 65_536;
    private const int DefaultSeededRowCount = 500;
    private static readonly XNamespace ShowPlanNs = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    private readonly Task02SqlServerFactory _factory = factory;
    private readonly ITestOutputHelper _output = output;

    [Fact]
    public async Task GetGrantsAsync_AfterCoveringIndexMigration_EliminatesSortAndKeyLookupAndReducesLogicalReads()
    {
        int rowCount = ResolveRowCount();
        string databaseName = $"GrantIndexPerf_{Guid.NewGuid():N}";
        string connectionString = Task02SqlServerFactory.BuildConnectionString(databaseName);

        using ServiceProvider operationalProvider = CreateStoreOptionsProvider(new OperationalStoreOptions());
        using ServiceProvider configurationProvider = CreateStoreOptionsProvider(new ConfigurationStoreOptions());

        DbContextOptions<PersistedGrantDbContext> operationalOptions =
            new DbContextOptionsBuilder<PersistedGrantDbContext>()
                .UseApplicationServiceProvider(operationalProvider)
                .UseSqlServer(connectionString, sql => sql.MigrationsAssembly(typeof(Program).Assembly.FullName))
                .Options;

        await using var migrationContext = new PersistedGrantDbContext(operationalOptions);
        try
        {
            await migrationContext.GetService<IMigrator>().MigrateAsync(BaselineMigrationId);
            await BulkSeedLargePersistedGrantsAsync(connectionString, rowCount);
            await UpdateStatisticsAsync(connectionString);

            MeasurementResult before = await MeasureGetGrantsPageAsync(
                connectionString,
                _factory.ConfigurationConnectionString,
                operationalProvider,
                configurationProvider);

            await migrationContext.Database.MigrateAsync();
            Assert.Empty(await migrationContext.Database.GetPendingMigrationsAsync());
            await UpdateStatisticsAsync(connectionString);

            MeasurementResult after = await MeasureGetGrantsPageAsync(
                connectionString,
                _factory.ConfigurationConnectionString,
                operationalProvider,
                configurationProvider);

            _output.WriteLine($"Seeded rows: {rowCount} (each Data payload: {PayloadLength} chars)");
            _output.WriteLine(
                $"BEFORE migration: totalLogicalReads={before.TotalLogicalReads}, pageLogicalReads={before.PageQueryLogicalReads}, elapsedMs={before.ElapsedMilliseconds:F2}, hasSort={before.HasSortOperator}, hasKeyLookup={before.HasKeyLookupOperator}, usesCoveringIndex={before.UsesCoveringIndex}");
            _output.WriteLine(
                $"AFTER  migration: totalLogicalReads={after.TotalLogicalReads}, pageLogicalReads={after.PageQueryLogicalReads}, elapsedMs={after.ElapsedMilliseconds:F2}, hasSort={after.HasSortOperator}, hasKeyLookup={after.HasKeyLookupOperator}, usesCoveringIndex={after.UsesCoveringIndex}");

            Assert.Equal(rowCount, before.Result.TotalCount);
            Assert.Equal(rowCount, after.Result.TotalCount);
            Assert.Equal(
                before.Result.Items.Select(i => i.Key.Value).ToArray(),
                after.Result.Items.Select(i => i.Key.Value).ToArray());

            Assert.False(before.UsesCoveringIndex);
            Assert.True(after.UsesCoveringIndex,
                $"Expected SQL Server plan to use {CoveringIndexName}. Plan XML:\n{after.ShowPlanXml}");
            Assert.True(after.IsCoveringIndexOrderedScan,
                $"Expected ordered scan of {CoveringIndexName}. Plan XML:\n{after.ShowPlanXml}");
            Assert.False(after.HasSortOperator,
                $"Expected no Sort operator after migration. Plan XML:\n{after.ShowPlanXml}");
            Assert.False(after.HasKeyLookupOperator,
                $"Expected no Key Lookup operator after migration. Plan XML:\n{after.ShowPlanXml}");
            Assert.True(
                after.PageQueryLogicalReads < before.PageQueryLogicalReads,
                $"Expected page query logical reads to drop after migration (before={before.PageQueryLogicalReads}, after={after.PageQueryLogicalReads}).");
            Assert.True(
                after.TotalLogicalReads < before.TotalLogicalReads,
                $"Expected total logical reads to drop after migration (before={before.TotalLogicalReads}, after={after.TotalLogicalReads}).");
        }
        finally
        {
            await migrationContext.Database.EnsureDeletedAsync();
        }
    }

    private static int ResolveRowCount()
    {
        string? raw = Environment.GetEnvironmentVariable("GRANT_BENCHMARK_ROW_COUNT");
        return int.TryParse(raw, out int parsed) && parsed >= 100 ? parsed : DefaultSeededRowCount;
    }

    private static async Task BulkSeedLargePersistedGrantsAsync(string connectionString, int rowCount)
    {
        string payload = new('x', PayloadLength);
        DateTime baseTime = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);

        using var table = new DataTable();
        table.Columns.Add("Key", typeof(string));
        table.Columns.Add("Type", typeof(string));
        table.Columns.Add("SubjectId", typeof(string));
        table.Columns.Add("SessionId", typeof(string));
        table.Columns.Add("ClientId", typeof(string));
        table.Columns.Add("Description", typeof(string));
        table.Columns.Add("CreationTime", typeof(DateTime));
        table.Columns.Add("Expiration", typeof(DateTime));
        table.Columns.Add("ConsumedTime", typeof(DateTime));
        table.Columns.Add("Data", typeof(string));

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        using var bulkCopy = new SqlBulkCopy(connection)
        {
            DestinationTableName = "dbo.PersistedGrants",
            BatchSize = 500,
            BulkCopyTimeout = 300
        };

        foreach (DataColumn col in table.Columns)
            bulkCopy.ColumnMappings.Add(col.ColumnName, col.ColumnName);

        const int chunkSize = 500;
        for (int i = 0; i < rowCount; i++)
        {
            DateTime created = baseTime.AddSeconds(i / 2); // Intentional pairs with identical CreationTime
            table.Rows.Add(
                $"grant-key-{i:D6}",
                "refresh_token",
                $"user-{i % 50:D3}",
                $"session-{i % 100:D3}",
                $"client-{i % 5:D2}",
                $"Grant description {i}",
                created,
                created.AddDays(30),
                DBNull.Value,
                payload);

            if (table.Rows.Count >= chunkSize || i == rowCount - 1)
            {
                await bulkCopy.WriteToServerAsync(table);
                table.Clear();
            }
        }
    }

    private static async Task UpdateStatisticsAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("UPDATE STATISTICS dbo.PersistedGrants WITH FULLSCAN;", connection)
        {
            CommandTimeout = 180
        };
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<MeasurementResult> MeasureGetGrantsPageAsync(
        string operationalConnectionString,
        string configurationConnectionString,
        ServiceProvider operationalProvider,
        ServiceProvider configurationProvider)
    {
        var capturedCommands = new List<CapturedSqlCommand>();
        var interceptor = new SqlCaptureInterceptor(capturedCommands);

        await using var operationalConnection = new SqlConnection(operationalConnectionString);
        await operationalConnection.OpenAsync();

        DbContextOptions<PersistedGrantDbContext> operationalOptions =
            new DbContextOptionsBuilder<PersistedGrantDbContext>()
                .UseApplicationServiceProvider(operationalProvider)
                .UseSqlServer(operationalConnection)
                .AddInterceptors(interceptor)
                .Options;

        DbContextOptions<ConfigurationDbContext> configurationOptions =
            new DbContextOptionsBuilder<ConfigurationDbContext>()
                .UseApplicationServiceProvider(configurationProvider)
                .UseSqlServer(configurationConnectionString)
                .Options;

        await using var operationalDb = new PersistedGrantDbContext(operationalOptions);
        await using var configurationDb = new ConfigurationDbContext(configurationOptions);

        var service = new GrantListService(operationalDb, configurationDb, NoOpAuditWriter.Instance, TimeProvider.System);

        var stopwatch = Stopwatch.StartNew();
        ListResult<GrantListItem> result = await service.GetGrantsAsync(
            filter: null,
            pagination: Pagination.From(1, 25));
        stopwatch.Stop();

        CapturedSqlCommand pagedCommand = capturedCommands
            .Last(c => c.CommandText.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase));

        long totalLogicalReads = 0;
        long pageQueryLogicalReads = 0;
        foreach (CapturedSqlCommand captured in capturedCommands)
        {
            long reads = await MeasureLogicalReadsAsync(operationalConnectionString, captured);
            totalLogicalReads += reads;
            if (ReferenceEquals(captured, pagedCommand))
                pageQueryLogicalReads = reads;
        }

        string showPlanXml = await CaptureShowPlanXmlAsync(operationalConnectionString, pagedCommand);
        XDocument planDoc = XDocument.Parse(showPlanXml);

        var relOps = planDoc.Descendants(ShowPlanNs + "RelOp").ToList();
        bool hasSort = relOps.Any(op =>
            string.Equals((string?)op.Attribute("PhysicalOp"), "Sort", StringComparison.OrdinalIgnoreCase)
            || string.Equals((string?)op.Attribute("LogicalOp"), "Sort", StringComparison.OrdinalIgnoreCase));
        bool hasKeyLookup = relOps.Any(op =>
            string.Equals((string?)op.Attribute("PhysicalOp"), "Key Lookup", StringComparison.OrdinalIgnoreCase)
            || string.Equals((string?)op.Attribute("LogicalOp"), "Key Lookup", StringComparison.OrdinalIgnoreCase)
            || string.Equals((string?)op.Attribute("PhysicalOp"), "RID Lookup", StringComparison.OrdinalIgnoreCase));

        var indexScans = planDoc.Descendants(ShowPlanNs + "IndexScan").ToList();
        XElement? coveringScan = indexScans.FirstOrDefault(scan =>
            scan.Descendants(ShowPlanNs + "Object").Any(obj =>
                string.Equals((string?)obj.Attribute("Index"), $"[{CoveringIndexName}]",
                    StringComparison.OrdinalIgnoreCase)));

        bool usesCoveringIndex = coveringScan is not null;
        string? orderedAttr = (string?)coveringScan?.Attribute("Ordered");
        bool isCoveringIndexOrderedScan =
            string.Equals(orderedAttr, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(orderedAttr, "1", StringComparison.Ordinal);

        return new MeasurementResult(
            result,
            totalLogicalReads,
            pageQueryLogicalReads,
            stopwatch.Elapsed.TotalMilliseconds,
            showPlanXml,
            usesCoveringIndex,
            isCoveringIndexOrderedScan,
            hasSort,
            hasKeyLookup);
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

        return ParsePersistedGrantsLogicalReads(infoMessages).Sum();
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
                string s => $"DECLARE {name} nvarchar(4000) = N'{s.Replace("'", "''", StringComparison.Ordinal)}';",
                null or DBNull => $"DECLARE {name} nvarchar(4000) = NULL;",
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

    private static List<long> ParsePersistedGrantsLogicalReads(IEnumerable<string> messages)
    {
        var results = new List<long>();
        foreach (string message in messages)
        {
            Match match = Regex.Match(
                message,
                @"Table 'PersistedGrants'\..*?logical reads (\d+)",
                RegexOptions.IgnoreCase);
            if (match.Success && long.TryParse(match.Groups[1].Value, out long reads))
                results.Add(reads);
        }

        return results;
    }

    private static ServiceProvider CreateStoreOptionsProvider<TOptions>(TOptions options)
        where TOptions : class
    {
        var services = new ServiceCollection();
        services.AddSingleton(options);
        return services.BuildServiceProvider();
    }

    private sealed record CapturedSqlParameter(string Name, object? Value);

    private sealed record CapturedSqlCommand(string CommandText, IReadOnlyList<CapturedSqlParameter> Parameters);

    private sealed record MeasurementResult(
        ListResult<GrantListItem> Result,
        long TotalLogicalReads,
        long PageQueryLogicalReads,
        double ElapsedMilliseconds,
        string ShowPlanXml,
        bool UsesCoveringIndex,
        bool IsCoveringIndexOrderedScan,
        bool HasSortOperator,
        bool HasKeyLookupOperator);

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

    private sealed class NoOpAuditWriter : IAuditWriter
    {
        public static readonly NoOpAuditWriter Instance = new();

        public Task WriteAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
