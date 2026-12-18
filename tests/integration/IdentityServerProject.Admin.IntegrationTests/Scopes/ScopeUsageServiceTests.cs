using System.Data.Common;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject.Services.Scopes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Scopes;

public sealed class ScopeUsageServiceTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private ServiceProvider _storeOptionsProvider = null!;
    private readonly List<string> _executedSql = [];
    private SqlCaptureInterceptor _interceptor = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();

        _storeOptionsProvider = new ServiceCollection()
            .AddSingleton(new ConfigurationStoreOptions())
            .BuildServiceProvider();

        _interceptor = new SqlCaptureInterceptor(_executedSql);

        await using ConfigurationDbContext db = CreateDbContext();
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _connection.DisposeAsync();
        await _storeOptionsProvider.DisposeAsync();
    }

    [Fact]
    public async Task GetClientReferenceCountsAsync_EmptyScopeSet_ReturnsEmptyCountsWithoutQueryingDatabase()
    {
        await using ConfigurationDbContext db = CreateDbContext();
        var service = new ScopeUsageService(db);

        _executedSql.Clear();
        ScopeUsageCounts counts = await service.GetClientReferenceCountsAsync(ScopeSet.Empty);

        Assert.Equal(0, counts[ScopeName.Create("openid")]);
        Assert.Empty(_executedSql);
    }

    [Fact]
    public async Task GetClientReferenceCountsAsync_MixedReferencedAndUnreferencedScopes_ReturnsExactCounts()
    {
        string tag = Guid.NewGuid().ToString("N");
        string sharedScope = $"{tag}-shared";
        string singleScope = $"{tag}-single";
        string unusedScope = $"{tag}-unused";

        await using (ConfigurationDbContext seedDb = CreateDbContext())
        {
            seedDb.Clients.AddRange(
                MakeClient(tag, "1", sharedScope, singleScope),
                MakeClient(tag, "2", sharedScope),
                MakeClient(tag, "3", sharedScope));
            await seedDb.SaveChangesAsync();
        }

        await using ConfigurationDbContext db = CreateDbContext();
        var service = new ScopeUsageService(db);

        ScopeUsageCounts counts = await service.GetClientReferenceCountsAsync(
            ScopeSet.FromStrings(new[] { sharedScope, singleScope, unusedScope }));

        Assert.Equal(3, counts[ScopeName.Create(sharedScope)]);
        Assert.Equal(1, counts[ScopeName.Create(singleScope)]);
        Assert.Equal(0, counts[ScopeName.Create(unusedScope)]);
    }

    [Fact]
    public async Task GetClientReferenceCountsAsync_GeneratedSql_QueriesClientScopesDirectlyWithoutJoiningClients()
    {
        string tag = Guid.NewGuid().ToString("N");
        string scope = $"{tag}-direct";

        await using (ConfigurationDbContext seedDb = CreateDbContext())
        {
            seedDb.Clients.Add(MakeClient(tag, "direct", scope));
            await seedDb.SaveChangesAsync();
        }

        await using ConfigurationDbContext db = CreateDbContext();
        var service = new ScopeUsageService(db);

        _executedSql.Clear();
        ScopeUsageCounts counts = await service.GetClientReferenceCountsAsync(
            ScopeSet.FromStrings(new[] { scope }));

        Assert.Equal(1, counts[ScopeName.Create(scope)]);
        string sql = Assert.Single(_executedSql);
        Assert.Contains("ClientScopes", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("JOIN", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"Clients\"", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[Clients]", sql, StringComparison.OrdinalIgnoreCase);
    }

    private ConfigurationDbContext CreateDbContext()
    {
        DbContextOptions<ConfigurationDbContext> options = new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseApplicationServiceProvider(_storeOptionsProvider)
            .UseSqlite(_connection)
            .AddInterceptors(_interceptor)
            .Options;
        return new ConfigurationDbContext(options);
    }

    private static Client MakeClient(string tag, string suffix, params string[] scopes) => new()
    {
        ClientId = $"{tag}-client-{suffix}",
        ClientName = $"{tag} Client {suffix}",
        ProtocolType = "oidc",
        Enabled = true,
        AllowedScopes = scopes.Select(scope => new ClientScope { Scope = scope }).ToList()
    };

    private sealed class SqlCaptureInterceptor(List<string> executedSql) : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            executedSql.Add(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            executedSql.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
