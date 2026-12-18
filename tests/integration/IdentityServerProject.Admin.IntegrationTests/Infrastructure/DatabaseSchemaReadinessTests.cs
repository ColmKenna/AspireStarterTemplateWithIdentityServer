using Duende.IdentityServer.EntityFramework.DbContexts;
using IdentityServerProject.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

[Collection(Task02SqlServerCollection.Name)]
public sealed class DatabaseSchemaReadinessTests
{
    private readonly Task02SqlServerFactory _factory;

    public DatabaseSchemaReadinessTests(Task02SqlServerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FullyMigratedDatabases_PassReadOnlyReadinessValidation()
    {
        await _factory.RunInScopeAsync(services => services
            .GetRequiredService<IDatabaseSchemaReadinessValidator>()
            .EnsureReadyAsync());
    }

    [Fact]
    public async Task FullyMigratedIdentityDatabase_ContainsAuditFilterIndexes()
    {
        string[] expectedIndexes = new[]
        {
            "IX_AuditLogEntries_ActorSubjectId_Timestamp",
            "IX_AuditLogEntries_TargetId_Timestamp",
            "IX_AuditLogEntries_Category_Action_Timestamp",
            "IX_AuditLogEntries_Outcome_Timestamp",
            "IX_AuditLogEntries_Action_Timestamp",
            "IX_AuditLogEntries_CorrelationId"
        };

        await using var connection = new SqlConnection(_factory.IdentityConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT [name] FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.AuditLogEntries');",
            connection);
        await using SqlDataReader reader = await command.ExecuteReaderAsync();

        var actualIndexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync()) actualIndexes.Add(reader.GetString(0));

        foreach (string expectedIndex in expectedIndexes) Assert.Contains(expectedIndex, actualIndexes);
    }

    [Fact]
    public async Task FullyMigratedIdentityDatabase_ContainsAspNetUsersFullNameIndex()
    {
        await using var connection = new SqlConnection(_factory.IdentityConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT [name] FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.AspNetUsers') AND [name] = N'FullNameIndex';",
            connection);
        object? result = await command.ExecuteScalarAsync();

        Assert.Equal("FullNameIndex", result as string);
    }

    [Fact]
    public async Task FullyMigratedOperationalDatabase_ContainsPersistedGrantsFilterIndexes()
    {
        string[] expectedIndexes = new[]
        {
            "IX_PersistedGrants_SubjectId_CreationTime_Id",
            "IX_PersistedGrants_ClientId_CreationTime_Id",
            "IX_PersistedGrants_Type_CreationTime_Id"
        };

        await using var connection = new SqlConnection(_factory.OperationalConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT [name] FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PersistedGrants');",
            connection);
        await using SqlDataReader reader = await command.ExecuteReaderAsync();

        var actualIndexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync()) actualIndexes.Add(reader.GetString(0));

        foreach (string expectedIndex in expectedIndexes) Assert.Contains(expectedIndex, actualIndexes);
    }

    [Fact]
    public async Task FullyMigratedOperationalDatabase_ContainsPersistedGrantsCreationTimeCoveringIndex()
    {
        await using var connection = new SqlConnection(_factory.OperationalConnectionString);
        await connection.OpenAsync();

        await using var indexCommand = new SqlCommand(
            """
            SELECT i.type_desc, i.is_unique
            FROM sys.indexes AS i
            WHERE i.object_id = OBJECT_ID(N'dbo.PersistedGrants')
              AND i.name = N'IX_PersistedGrants_CreationTime_Covering';
            """,
            connection);

        await using (SqlDataReader reader = await indexCommand.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync(),
                "Expected IX_PersistedGrants_CreationTime_Covering to exist on dbo.PersistedGrants.");
            Assert.Equal("NONCLUSTERED", reader.GetString(0));
            Assert.False(reader.GetBoolean(1));
        }

        await using var columnsCommand = new SqlCommand(
            """
            SELECT c.name, ic.key_ordinal, ic.is_descending_key, ic.is_included_column
            FROM sys.indexes AS i
            INNER JOIN sys.index_columns AS ic
                ON i.object_id = ic.object_id AND i.index_id = ic.index_id
            INNER JOIN sys.columns AS c
                ON ic.object_id = c.object_id AND ic.column_id = c.column_id
            WHERE i.object_id = OBJECT_ID(N'dbo.PersistedGrants')
              AND i.name = N'IX_PersistedGrants_CreationTime_Covering'
            ORDER BY ic.is_included_column, ic.key_ordinal, ic.index_column_id;
            """,
            connection);

        var keyColumns = new List<(string Name, bool IsDescending)>();
        var includedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using (SqlDataReader reader = await columnsCommand.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                string columnName = reader.GetString(0);
                int keyOrdinal = reader.GetByte(1);
                bool isDescending = reader.GetBoolean(2);
                bool isIncluded = reader.GetBoolean(3);

                if (isIncluded)
                    includedColumns.Add(columnName);
                else if (keyOrdinal > 0)
                    keyColumns.Add((columnName, isDescending));
            }
        }

        Assert.Equal(2, keyColumns.Count);
        Assert.Equal(("CreationTime", true), keyColumns[0]);
        Assert.Equal(("Id", true), keyColumns[1]);

        string[] expectedIncludedColumns =
        {
            "Key",
            "Type",
            "SubjectId",
            "SessionId",
            "ClientId",
            "Description",
            "Expiration"
        };

        Assert.Equal(expectedIncludedColumns.Length, includedColumns.Count);
        foreach (string expectedColumn in expectedIncludedColumns)
            Assert.Contains(expectedColumn, includedColumns);

        Assert.DoesNotContain("Data", includedColumns);
        Assert.DoesNotContain("ConsumedTime", includedColumns);
        Assert.DoesNotContain(keyColumns, k => string.Equals(k.Name, "Data", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(keyColumns, k => string.Equals(k.Name, "ConsumedTime", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task LegacySchemaWithoutHistory_FailsBeforeSeedAndNamesRequiredBundle()
    {
        string databaseName = $"Task06_Pending_{Guid.NewGuid():N}";
        var builder = new SqlConnectionStringBuilder(_factory.IdentityConnectionString)
        {
            InitialCatalog = databaseName
        };
        DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(builder.ConnectionString, sql =>
                sql.MigrationsAssembly(typeof(Program).Assembly.FullName))
            .Options;

        await using var pendingApplicationDb = new ApplicationDbContext(options);
        try
        {
            // Models the old EnsureCreated deployment: current tables exist, but migration
            // history does not. Test setup may create schema; production startup never does.
            await pendingApplicationDb.Database.EnsureCreatedAsync();

            await _factory.RunInScopeAsync(async services =>
            {
                var validator = new DatabaseSchemaReadinessValidator(
                    pendingApplicationDb,
                    services.GetRequiredService<ConfigurationDbContext>(),
                    services.GetRequiredService<PersistedGrantDbContext>(),
                    NullLogger<DatabaseSchemaReadinessValidator>.Instance);

                InvalidOperationException error =
                    await Assert.ThrowsAsync<InvalidOperationException>(() => validator.EnsureReadyAsync());

                Assert.Contains(nameof(ApplicationDbContext), error.Message, StringComparison.Ordinal);
                Assert.Contains("identity", error.Message, StringComparison.Ordinal);
                Assert.False(await pendingApplicationDb.Users.AnyAsync());
            });
        }
        finally
        {
            await pendingApplicationDb.Database.EnsureDeletedAsync();
        }
    }
}