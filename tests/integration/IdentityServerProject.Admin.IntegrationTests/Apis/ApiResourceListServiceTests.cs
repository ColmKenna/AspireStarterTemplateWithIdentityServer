using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Apis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Apis;

/// <summary>
///     Integration tests for <see cref="ApiResourceListService" /> exercised against the
///     shared SQLite in-memory database provided by <see cref="AdminWebFactory" />.
/// </summary>
public class ApiResourceListServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public ApiResourceListServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private static ApiResource MakeApiResource(string tag, string suffix, bool enabled = true, int scopeCount = 0)
    {
        var resource = new ApiResource
        {
            Name = $"{tag}-api-{suffix}",
            DisplayName = $"{tag} API {suffix}",
            Description = $"Description for {suffix}",
            Enabled = enabled,
            ShowInDiscoveryDocument = true,
            Scopes = new List<ApiResourceScope>()
        };

        for (int i = 1; i <= scopeCount; i++)
            resource.Scopes.Add(new ApiResourceScope
            {
                Scope = $"{tag}-scope-{i}"
            });

        return resource;
    }

    private async Task SeedAsync(params ApiResource[] resources)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            db.ApiResources.AddRange(resources);
            await db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task Should_ReturnOnlyMatchingResource_When_GetApiResourcesFilteringByResourceName()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeApiResource(tag, "alpha"), MakeApiResource(tag, "beta"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceListService service = sp.GetRequiredService<IApiResourceListService>();

            ListResult<ApiResourceListItem> result =
                await service.GetApiResourcesAsync(new ListQuery($"{tag}-api-alpha", Pagination.From(1, 10)));

            ApiResourceListItem item = Assert.Single(result.Items);
            Assert.Equal($"{tag}-api-alpha", item.Name);
        });
    }

    [Fact]
    public async Task Should_ReturnOnlyMatchingResource_When_GetApiResourcesFilteringByDisplayName()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeApiResource(tag, "gamma"), MakeApiResource(tag, "delta"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceListService service = sp.GetRequiredService<IApiResourceListService>();

            ListResult<ApiResourceListItem> result =
                await service.GetApiResourcesAsync(new ListQuery($"{tag} API delta", Pagination.From(1, 10)));

            ApiResourceListItem item = Assert.Single(result.Items);
            Assert.Equal($"{tag}-api-delta", item.Name);
        });
    }

    [Fact]
    public async Task Should_ReturnMatch_When_GetApiResourcesWithFilterIsCaseInsensitive()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeApiResource(tag, "epsilon"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceListService service = sp.GetRequiredService<IApiResourceListService>();

            ListResult<ApiResourceListItem> result =
                await service.GetApiResourcesAsync(new ListQuery($"{tag} API EPSILON".ToUpperInvariant(),
                    Pagination.From(1, 10)));

            Assert.Single(result.Items);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Should_ReturnResourcesOrderedByName_When_GetApiResourcesWithNoFilter(string? filter)
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeApiResource(tag, "zeta"), MakeApiResource(tag, "alpha2"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceListService service = sp.GetRequiredService<IApiResourceListService>();

            ListResult<ApiResourceListItem> result =
                await service.GetApiResourcesAsync(new ListQuery(filter, Pagination.From(1, 200)));

            Assert.Equal([$"{tag}-api-alpha2", $"{tag}-api-zeta"],
                result.Items.Select(x => x.Name).Where(name => name.StartsWith(tag, StringComparison.Ordinal)));
        });
    }

    [Fact]
    public async Task Should_ReturnCorrectPageAndTotalCount_When_GetApiResourcesWithPagination()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(
            MakeApiResource(tag, "1"), MakeApiResource(tag, "2"), MakeApiResource(tag, "3"),
            MakeApiResource(tag, "4"), MakeApiResource(tag, "5"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceListService service = sp.GetRequiredService<IApiResourceListService>();

            ListResult<ApiResourceListItem> result =
                await service.GetApiResourcesAsync(new ListQuery(tag, Pagination.From(2, 2)));

            Assert.Equal(2, result.Items.Count);
            Assert.Equal(5, result.TotalCount);
            Assert.Equal(2, result.PageNumber);
        });
    }

    [Fact]
    public async Task Should_ReturnEmptyItemsWithCorrectTotalCount_When_GetApiResourcesWithPageNumberBeyondLastPage()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeApiResource(tag, "1"), MakeApiResource(tag, "2"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceListService service = sp.GetRequiredService<IApiResourceListService>();

            ListResult<ApiResourceListItem> result =
                await service.GetApiResourcesAsync(new ListQuery(tag, Pagination.From(99, 10)));

            Assert.Empty(result.Items);
            Assert.Equal(2, result.TotalCount);
            Assert.Equal(99, result.PageNumber);
        });
    }

    [Fact]
    public async Task Should_MapEnabledFalse_When_GetApiResourcesWithResourceDisabled()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeApiResource(tag, "off", false));

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceListService service = sp.GetRequiredService<IApiResourceListService>();

            ListResult<ApiResourceListItem> result =
                await service.GetApiResourcesAsync(new ListQuery(tag, Pagination.From(1, 10)));

            Assert.False(Assert.Single(result.Items).Enabled);
        });
    }

    [Fact]
    public async Task Should_IncludeScopeCount_When_GetApiResources()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeApiResource(tag, "scopes", scopeCount: 3));

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceListService service = sp.GetRequiredService<IApiResourceListService>();

            ListResult<ApiResourceListItem> result =
                await service.GetApiResourcesAsync(new ListQuery(tag, Pagination.From(1, 10)));

            Assert.Equal(3, Assert.Single(result.Items).ScopeCount);
        });
    }

    [Fact]
    public async Task Should_ReturnEmptyResultWithZeroTotalCount_When_GetApiResourcesWithNoMatchingResources()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceListService service = sp.GetRequiredService<IApiResourceListService>();

            ListResult<ApiResourceListItem> result =
                await service.GetApiResourcesAsync(new ListQuery(tag, Pagination.From(1, 10)));

            Assert.Empty(result.Items);
            Assert.Equal(0, result.TotalCount);
        });
    }

    [Fact]
    public async Task Should_MatchPrefixOnNameAndDisplayNameAndExcludeMidString_When_GetApiResourcesWithFilter()
    {
        string tag = Guid.NewGuid().ToString("N");
        ApiResource nameMatch = MakeApiResource(tag, "name-only");
        nameMatch.Name = $"{tag}-prefix-api";
        nameMatch.DisplayName = "Unrelated API";

        ApiResource displayMatch = MakeApiResource(tag, "display-only");
        displayMatch.Name = $"unrelated-{tag}-mid";
        displayMatch.DisplayName = $"{tag} Prefix Display";

        ApiResource midStringOnly = MakeApiResource(tag, "mid-only");
        midStringOnly.Name = $"other-{tag}-suffix";
        midStringOnly.DisplayName = $"Other {tag} Suffix";

        await SeedAsync(nameMatch, displayMatch, midStringOnly);

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceListService service = sp.GetRequiredService<IApiResourceListService>();

            ListResult<ApiResourceListItem> nameResult =
                await service.GetApiResourcesAsync(new ListQuery($"  {tag.ToUpperInvariant()}-PREFIX  ", Pagination.From(1, 10)));
            Assert.Equal(nameMatch.Name, Assert.Single(nameResult.Items).Name);

            ListResult<ApiResourceListItem> displayResult =
                await service.GetApiResourcesAsync(new ListQuery($"  {tag.ToUpperInvariant()} PREFIX  ", Pagination.From(1, 10)));
            Assert.Equal(displayMatch.Name, Assert.Single(displayResult.Items).Name);

            ListResult<ApiResourceListItem> midResult =
                await service.GetApiResourcesAsync(new ListQuery(tag, Pagination.From(1, 10)));
            Assert.Equal(2, midResult.TotalCount);
            Assert.DoesNotContain(midResult.Items, item => item.Name == midStringOnly.Name);
        });
    }

    [Fact]
    public async Task Should_EmitPrefixLikeWithoutLeadingWildcardAndEscapeWildcards_When_GetApiResourcesWithFilter()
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
            var service = new ApiResourceListService(interceptedDb);

            await service.GetApiResourcesAsync(new ListQuery("  api%_[]  ", Pagination.From(1, 20)));

            Assert.Equal(2, capture.Commands.Count);
            ListQuerySqlCaptureInterceptor.AssertAllLikePatternsArePrefixOnly(
                capture.Commands,
                expectedPattern: "api[%][_][[][]]%");
        });
    }
}