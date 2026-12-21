using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.ApiScopes;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Scopes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.ApiScopes;

/// <summary>
///     Integration tests for <see cref="ApiScopeListService" /> exercised against the
///     shared SQLite in-memory database provided by <see cref="AdminWebFactory" />.
/// </summary>
public class ApiScopeListServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public ApiScopeListServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private static ApiScope MakeApiScope(string tag, string suffix, bool enabled = true) => new()
    {
        Name = $"{tag}-scope-{suffix}",
        DisplayName = $"{tag} Scope {suffix}",
        Description = $"Description for {suffix}",
        Enabled = enabled,
        Required = false,
        Emphasize = false,
        ShowInDiscoveryDocument = true
    };

    private static Client MakeClient(string tag, string suffix, params string[] allowedScopes)
    {
        var client = new Client
        {
            ClientId = $"{tag}-client-{suffix}",
            ClientName = $"{tag} Client {suffix}",
            ProtocolType = "oidc",
            Enabled = true,
            AllowedScopes = new List<ClientScope>()
        };

        foreach (string scope in allowedScopes) client.AllowedScopes.Add(new ClientScope { Scope = scope });

        return client;
    }

    private async Task SeedAsync(IEnumerable<ApiScope>? scopes = null, IEnumerable<Client>? clients = null)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            if (scopes != null) db.ApiScopes.AddRange(scopes);
            if (clients != null) db.Clients.AddRange(clients);
            await db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task Should_ReturnOnlyMatchingScope_When_GetApiScopesFilteringByName()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(new[] { MakeApiScope(tag, "alpha"), MakeApiScope(tag, "beta") });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService service = sp.GetRequiredService<IApiScopeListService>();

            ListResult<ApiScopeListItem> result =
                await service.GetApiScopesAsync(new ListQuery($"{tag}-scope-alpha", Pagination.From(1, 10)));

            ApiScopeListItem item = Assert.Single(result.Items);
            Assert.Equal($"{tag}-scope-alpha", item.Name);
        });
    }

    [Fact]
    public async Task Should_ReturnOnlyMatchingScope_When_GetApiScopesFilteringByDisplayName()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(new[] { MakeApiScope(tag, "gamma"), MakeApiScope(tag, "delta") });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService service = sp.GetRequiredService<IApiScopeListService>();

            ListResult<ApiScopeListItem> result =
                await service.GetApiScopesAsync(new ListQuery($"{tag} Scope delta", Pagination.From(1, 10)));

            ApiScopeListItem item = Assert.Single(result.Items);
            Assert.Equal($"{tag}-scope-delta", item.Name);
        });
    }

    [Fact]
    public async Task Should_ReturnMatch_When_GetApiScopesWithFilterIsCaseInsensitive()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(new[] { MakeApiScope(tag, "epsilon") });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService service = sp.GetRequiredService<IApiScopeListService>();

            ListResult<ApiScopeListItem> result =
                await service.GetApiScopesAsync(new ListQuery($"{tag} SCOPE EPSILON".ToUpperInvariant(),
                    Pagination.From(1, 10)));

            Assert.Single(result.Items);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Should_ReturnScopesOrderedByName_When_GetApiScopesWithNoFilter(string? filter)
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(new[] { MakeApiScope(tag, "zeta"), MakeApiScope(tag, "alpha2") });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService service = sp.GetRequiredService<IApiScopeListService>();

            ListResult<ApiScopeListItem> result =
                await service.GetApiScopesAsync(new ListQuery(filter, Pagination.From(1, 200)));

            Assert.Equal([$"{tag}-scope-alpha2", $"{tag}-scope-zeta"],
                result.Items.Select(x => x.Name).Where(name => name.StartsWith(tag, StringComparison.Ordinal)));
        });
    }

    [Fact]
    public async Task Should_ReturnCorrectPageAndTotalCount_When_GetApiScopesWithPagination()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(new[]
        {
            MakeApiScope(tag, "1"), MakeApiScope(tag, "2"), MakeApiScope(tag, "3"),
            MakeApiScope(tag, "4"), MakeApiScope(tag, "5")
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService service = sp.GetRequiredService<IApiScopeListService>();

            ListResult<ApiScopeListItem> result =
                await service.GetApiScopesAsync(new ListQuery(tag, Pagination.From(2, 2)));

            Assert.Equal(2, result.Items.Count);
            Assert.Equal(5, result.TotalCount);
            Assert.Equal(2, result.PageNumber);
        });
    }

    [Fact]
    public async Task Should_MapEnabledFalse_When_GetApiScopesWithScopeDisabled()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(new[] { MakeApiScope(tag, "off", false) });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService service = sp.GetRequiredService<IApiScopeListService>();

            ListResult<ApiScopeListItem> result =
                await service.GetApiScopesAsync(new ListQuery(tag, Pagination.From(1, 10)));

            Assert.False(Assert.Single(result.Items).Enabled);
        });
    }

    [Fact]
    public async Task Should_ReturnEmptyResultWithZeroTotalCount_When_GetApiScopesWithNoMatchingScopes()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService service = sp.GetRequiredService<IApiScopeListService>();

            ListResult<ApiScopeListItem> result =
                await service.GetApiScopesAsync(new ListQuery(tag, Pagination.From(1, 10)));

            Assert.Empty(result.Items);
            Assert.Equal(0, result.TotalCount);
        });
    }

    [Fact]
    public async Task Should_ReportZeroClientReferenceCount_When_GetApiScopesWithScopeUnreferenced()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(new[] { MakeApiScope(tag, "unused") });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService service = sp.GetRequiredService<IApiScopeListService>();

            ListResult<ApiScopeListItem> result =
                await service.GetApiScopesAsync(new ListQuery(tag, Pagination.From(1, 10)));

            Assert.Equal(0, Assert.Single(result.Items).ClientReferenceCount);
        });
    }

    [Fact]
    public async Task Should_ReportDistinctClientCount_When_GetApiScopesWithScopeReferencedByMultipleClients()
    {
        string tag = Guid.NewGuid().ToString("N");
        string scopeName = $"{tag}-scope-shared";
        await SeedAsync(
            new[] { MakeApiScope(tag, "shared") },
            new[]
            {
                MakeClient(tag, "a", scopeName),
                MakeClient(tag, "b", scopeName)
            });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService service = sp.GetRequiredService<IApiScopeListService>();

            ListResult<ApiScopeListItem> result =
                await service.GetApiScopesAsync(new ListQuery(tag, Pagination.From(1, 10)));

            Assert.Equal(2, Assert.Single(result.Items).ClientReferenceCount);
        });
    }

    [Fact]
    public async Task Should_DeleteAndReturnDeleted_When_DeleteApiScopeWithScopeUnreferenced()
    {
        string tag = Guid.NewGuid().ToString("N");
        string scopeName = $"{tag}-scope-deleteme";
        await SeedAsync(new[] { MakeApiScope(tag, "deleteme") });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService service = sp.GetRequiredService<IApiScopeListService>();

            ApiScopeDeleteResult result = await service.DeleteApiScopeAsync(scopeName);

            Assert.Equal(ApiScopeDeleteResult.Deleted, result);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            bool exists = await db.ApiScopes.AnyAsync(s => s.Name == scopeName);
            Assert.False(exists);
        });
    }

    [Fact]
    public async Task Should_ReturnBlockedAndLeaveScopeIntact_When_DeleteApiScopeWithScopeReferencedByClient()
    {
        string tag = Guid.NewGuid().ToString("N");
        string scopeName = $"{tag}-scope-inuse";
        await SeedAsync(
            new[] { MakeApiScope(tag, "inuse") },
            new[] { MakeClient(tag, "holder", scopeName) });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService service = sp.GetRequiredService<IApiScopeListService>();

            ApiScopeDeleteResult result = await service.DeleteApiScopeAsync(scopeName);

            Assert.Equal(ApiScopeDeleteResult.Blocked, result);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            bool exists = await db.ApiScopes.AnyAsync(s => s.Name == scopeName);
            Assert.True(exists);
        });
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_DeleteApiScopeWithMissingScope()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService service = sp.GetRequiredService<IApiScopeListService>();

            ApiScopeDeleteResult result = await service.DeleteApiScopeAsync($"missing-scope-{Guid.NewGuid():N}");

            Assert.Equal(ApiScopeDeleteResult.NotFound, result);
        });
    }

    [Fact]
    public async Task Should_MatchPrefixOnNameAndDisplayNameAndExcludeMidString_When_GetApiScopesWithFilter()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApiScope nameMatch = MakeApiScope(tag, "name-only");
        nameMatch.Name = $"{tag}-prefix-scope";
        nameMatch.DisplayName = "Unrelated Scope";

        ApiScope displayMatch = MakeApiScope(tag, "display-only");
        displayMatch.Name = $"unrelated-{tag}-mid";
        displayMatch.DisplayName = $"{tag} Prefix Display";

        ApiScope midStringOnly = MakeApiScope(tag, "mid-only");
        midStringOnly.Name = $"other-{tag}-suffix";
        midStringOnly.DisplayName = $"Other {tag} Suffix";

        await SeedAsync(new[] { nameMatch, displayMatch, midStringOnly });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService service = sp.GetRequiredService<IApiScopeListService>();

            ListResult<ApiScopeListItem> nameResult =
                await service.GetApiScopesAsync(new ListQuery($"  {tag.ToUpperInvariant()}-PREFIX  ", Pagination.From(1, 10)));
            Assert.Equal(nameMatch.Name, Assert.Single(nameResult.Items).Name);

            ListResult<ApiScopeListItem> displayResult =
                await service.GetApiScopesAsync(new ListQuery($"  {tag.ToUpperInvariant()} PREFIX  ", Pagination.From(1, 10)));
            Assert.Equal(displayMatch.Name, Assert.Single(displayResult.Items).Name);

            ListResult<ApiScopeListItem> midResult =
                await service.GetApiScopesAsync(new ListQuery(tag, Pagination.From(1, 10)));
            Assert.Equal(2, midResult.TotalCount);
            Assert.DoesNotContain(midResult.Items, item => item.Name == midStringOnly.Name);
        });
    }

    [Fact]
    public async Task Should_EmitPrefixLikeWithoutLeadingWildcardAndEscapeWildcards_When_GetApiScopesWithFilter()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            await using var connection = SqlitePlanDatabase.Snapshot(db.Database.GetDbConnection());
            using ServiceProvider storeProvider = new ServiceCollection()
                .AddSingleton(new ConfigurationStoreOptions())
                .BuildServiceProvider();

            var capture = new ListQuerySqlCaptureInterceptor();
            DbContextOptions<ConfigurationDbContext> options = new DbContextOptionsBuilder<ConfigurationDbContext>()
                .UseApplicationServiceProvider(storeProvider)
                .UseSqlite(connection)
                .AddInterceptors(capture)
                .Options;

            await using var interceptedDb = new ConfigurationDbContext(options);
            var service = new ApiScopeListService(
                interceptedDb,
                sp.GetRequiredService<IScopeUsageService>(),
                sp.GetRequiredService<IAuditWriter>(),
                sp.GetRequiredService<IConfigurationStoreCacheInvalidator>());

            await service.GetApiScopesAsync(new ListQuery("  scope%_[]  ", Pagination.From(1, 20)));

            Assert.Equal(2, capture.Commands.Count);
            ListQuerySqlCaptureInterceptor.AssertAllLikePatternsArePrefixOnly(
                capture.Commands,
                expectedPattern: "scope[%][_][[][]]%");
        });
    }
}