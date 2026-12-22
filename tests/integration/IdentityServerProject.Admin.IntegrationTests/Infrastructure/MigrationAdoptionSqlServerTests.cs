using System.Globalization;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

[Collection(Task02SqlServerCollection.Name)]
public sealed class MigrationAdoptionSqlServerTests(Task02SqlServerFactory factory)
{
    private const string ProductVersion = "10.0.10";

    [Theory]
    [InlineData("ApplicationDbContext", "20260810232228_AddAuditLogEnhancements",
        "B47BFC21BEAE809E7CB40E84AABA3252061DF51755E72F43AB983C18FBAC745F", 106)]
    [InlineData("ConfigurationDbContext", "20260812232901_InitialDuendeConfiguration",
        "C66387366F23AAD1A5482E061F23FECA352C5D08230EB6D2F1948EFE1B972313", 429)]
    [InlineData("PersistedGrantDbContext", "20260812232913_InitialDuendeOperational",
        "A79B90BFE13438069C6EEDDCDA254FC9614016628BE5F2B01BDDBB18EC3C3096", 127)]
    public async Task Should_AdoptIdempotentlyThenMigrateToCurrent_When_ExactBaseline(
        string contextName,
        string baselineMigration,
        string fingerprint,
        int itemCount)
    {
        string databaseName = $"Task06_Adoption_{Guid.NewGuid():N}";
        string connectionString = factory.BuildConnectionString(databaseName);
        (DbContext context, ServiceProvider? provider) = CreateContext(contextName, connectionString);
        await using (context)
        using (provider)
            try
            {
                await context.GetService<IMigrator>().MigrateAsync(baselineMigration);
                await context.Database.ExecuteSqlRawAsync("DROP TABLE dbo.__EFMigrationsHistory;");

                await ExecuteAdoptionAsync(connectionString, contextName, baselineMigration, fingerprint, itemCount);
                await ExecuteAdoptionAsync(connectionString, contextName, baselineMigration, fingerprint, itemCount);

                int historyCount = await context.Database
                    .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM dbo.__EFMigrationsHistory")
                    .SingleAsync();
                Assert.Equal(1, historyCount);

                await context.Database.MigrateAsync();
                Assert.Empty(await context.Database.GetPendingMigrationsAsync());

                if (string.Equals(contextName, "ConfigurationDbContext", StringComparison.Ordinal))
                {
                    int scopeIndexCount = await context.Database.SqlQueryRaw<int>(
                            """
                            SELECT COUNT(*) AS Value
                            FROM sys.indexes i
                            INNER JOIN sys.index_columns ic
                                ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                            INNER JOIN sys.columns c
                                ON ic.object_id = c.object_id AND ic.column_id = c.column_id
                            WHERE i.object_id = OBJECT_ID(N'dbo.ClientScopes')
                              AND i.name = N'IX_ClientScopes_Scope'
                              AND i.type_desc = N'NONCLUSTERED'
                              AND ic.key_ordinal = 1
                              AND c.name = N'Scope'
                            """)
                        .SingleAsync();
                    Assert.Equal(1, scopeIndexCount);
                }
            }
            finally
            {
                await context.Database.EnsureDeletedAsync();
            }
    }

    [Fact]
    public async Task Should_BeRejectedWithoutHistoryStamp_When_PartialBaseline()
    {
        const string contextName = "ApplicationDbContext";
        const string baselineMigration = "20260810232228_AddAuditLogEnhancements";
        const string fingerprint = "B47BFC21BEAE809E7CB40E84AABA3252061DF51755E72F43AB983C18FBAC745F";
        string databaseName = $"Task06_Partial_{Guid.NewGuid():N}";
        string connectionString = factory.BuildConnectionString(databaseName);
        (DbContext context, ServiceProvider? provider) = CreateContext(contextName, connectionString);
        await using (context)
        using (provider)
            try
            {
                await context.GetService<IMigrator>().MigrateAsync(baselineMigration);
                await context.Database.ExecuteSqlRawAsync(
                    "DROP TABLE dbo.__EFMigrationsHistory; " +
                    "DROP INDEX IX_AspNetUserClaims_UserId ON dbo.AspNetUserClaims;");

                SqlException error = await Assert.ThrowsAsync<SqlException>(() => ExecuteAdoptionAsync(
                    connectionString,
                    contextName,
                    baselineMigration,
                    fingerprint,
                    106));

                Assert.Equal(51002, error.Number);
                int historyExists = await context.Database.SqlQueryRaw<int>(
                        "SELECT CASE WHEN OBJECT_ID(N'dbo.__EFMigrationsHistory', N'U') IS NULL THEN 0 ELSE 1 END AS Value")
                    .SingleAsync();
                Assert.Equal(0, historyExists);
            }
            finally
            {
                await context.Database.EnsureDeletedAsync();
            }
    }

    [Fact]
    public async Task Should_AddOpenIdScope_When_NewConfigurationDatabaseIsMigrated()
    {
        await WithConfigurationDatabaseAsync(async context =>
        {
            await context.Database.MigrateAsync();

            IdentityResource openId = await context.IdentityResources
                .Include(resource => resource.UserClaims)
                .SingleAsync();
            Assert.Equal("openid", openId.Name);
            Assert.True(openId.Enabled);
            Assert.True(openId.Required);
            Assert.True(openId.ShowInDiscoveryDocument);
            Assert.True(openId.NonEditable);
            Assert.Equal("sub", Assert.Single(openId.UserClaims).Type);
        });
    }

    [Fact]
    public async Task Should_KeepExistingOpenIdScope_When_ConfigurationDatabaseIsUpgraded()
    {
        await WithConfigurationDatabaseAsync(async context =>
        {
            await context.GetService<IMigrator>().MigrateAsync("20261221111500_AddAdminListDisplayNameIndexes");
            context.IdentityResources.Add(new IdentityResource
            {
                Name = "openid",
                DisplayName = "Chosen by an operator",
                UserClaims = [new IdentityResourceClaim { Type = "sub" }]
            });
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();

            await context.Database.MigrateAsync();

            IdentityResource openId = await context.IdentityResources
                .Include(resource => resource.UserClaims)
                .SingleAsync();
            Assert.Equal("Chosen by an operator", openId.DisplayName);
            Assert.Single(openId.UserClaims);
        });
    }

    private async Task WithConfigurationDatabaseAsync(Func<ConfigurationDbContext, Task> test)
    {
        string connectionString = factory.BuildConnectionString($"OpenId_{Guid.NewGuid():N}");
        (DbContext context, ServiceProvider? provider) = CreateContext("ConfigurationDbContext", connectionString);
        await using (context)
        using (provider)
            try
            {
                await test((ConfigurationDbContext)context);
            }
            finally
            {
                await context.Database.EnsureDeletedAsync();
            }
    }

    private static (DbContext Context, ServiceProvider? Provider) CreateContext(
        string contextName,
        string connectionString)
    {
        switch (contextName)
        {
            case "ApplicationDbContext":
                return (new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                    .UseSqlServer(connectionString, ConfigureMigrations)
                    .Options), null);

            case "ConfigurationDbContext":
            {
                ServiceProvider provider = new ServiceCollection()
                    .AddSingleton(new ConfigurationStoreOptions())
                    .BuildServiceProvider();
                DbContextOptions<ConfigurationDbContext> options = new DbContextOptionsBuilder<ConfigurationDbContext>()
                    .UseApplicationServiceProvider(provider)
                    .UseSqlServer(connectionString, ConfigureMigrations)
                    .Options;
                return (new ConfigurationDbContext(options), provider);
            }

            case "PersistedGrantDbContext":
            {
                ServiceProvider provider = new ServiceCollection()
                    .AddSingleton(new OperationalStoreOptions())
                    .BuildServiceProvider();
                DbContextOptions<PersistedGrantDbContext> options =
                    new DbContextOptionsBuilder<PersistedGrantDbContext>()
                        .UseApplicationServiceProvider(provider)
                        .UseSqlServer(connectionString, ConfigureMigrations)
                        .Options;
                return (new PersistedGrantDbContext(options), provider);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(contextName));
        }
    }

    private static void ConfigureMigrations(SqlServerDbContextOptionsBuilder sql) =>
        sql.MigrationsAssembly(typeof(Program).Assembly.FullName);

    private static async Task ExecuteAdoptionAsync(
        string connectionString,
        string contextName,
        string baselineMigration,
        string fingerprint,
        int itemCount)
    {
        string scriptPath = Path.Combine(
            AppContext.BaseDirectory,
            "Data",
            "AdoptionScripts",
            "MigrationAdoption.sql");
        string script = await File.ReadAllTextAsync(scriptPath);
        script = script
            .Replace("$(ContextName)", contextName, StringComparison.Ordinal)
            .Replace("$(BaselineMigrationId)", baselineMigration, StringComparison.Ordinal)
            .Replace("$(ProductVersion)", ProductVersion, StringComparison.Ordinal)
            .Replace("$(ExpectedFingerprint)", fingerprint, StringComparison.Ordinal)
            .Replace("$(ExpectedItemCount)", itemCount.ToString(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(script, connection) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync();
    }
}