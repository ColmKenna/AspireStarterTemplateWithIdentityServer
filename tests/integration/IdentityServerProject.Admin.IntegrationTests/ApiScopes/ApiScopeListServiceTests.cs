using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.ApiScopes;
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
}