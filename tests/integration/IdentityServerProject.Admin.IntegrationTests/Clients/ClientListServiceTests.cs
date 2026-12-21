using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Clients;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Clients;

/// <summary>
///     Integration tests for <see cref="ClientListService" /> exercised against the
///     shared SQLite in-memory database provided by <see cref="AdminWebFactory" />.
/// </summary>
public class ClientListServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public ClientListServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private static Client MakeClient(string tag, string suffix, bool enabled = true,
        string grantType = "authorization_code") => new()
    {
        ClientId = $"{tag}-client-{suffix}",
        ClientName = $"{tag} Client {suffix}",
        Description = $"Description for {suffix}",
        Enabled = enabled,
        ProtocolType = "oidc",
        AllowedGrantTypes = new List<ClientGrantType>
        {
            new() { GrantType = grantType }
        }
    };

    private async Task SeedAsync(params Client[] clients)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.Clients.AddRange(clients);
            await configDb.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task Should_ReturnOnlyMatchingClient_When_GetClientsFilteringByClientName()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(tag, "alpha"), MakeClient(tag, "beta"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientListService service = sp.GetRequiredService<IClientListService>();

            ListResult<ClientListItem> result =
                await service.GetClientsAsync(new ListQuery($"{tag} Client alpha", Pagination.From(1, 10)));

            ClientListItem item = Assert.Single(result.Items);
            Assert.Equal($"{tag}-client-alpha", item.ClientId);
        });
    }

    [Fact]
    public async Task Should_ReturnOnlyMatchingClient_When_GetClientsFilteringByClientId()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(tag, "gamma"), MakeClient(tag, "delta"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientListService service = sp.GetRequiredService<IClientListService>();

            ListResult<ClientListItem> result =
                await service.GetClientsAsync(new ListQuery($"{tag}-client-delta", Pagination.From(1, 10)));

            ClientListItem item = Assert.Single(result.Items);
            Assert.Equal($"{tag}-client-delta", item.ClientId);
        });
    }

    [Fact]
    public async Task Should_ReturnMatch_When_GetClientsWithFilterIsCaseInsensitive()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(tag, "epsilon"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientListService service = sp.GetRequiredService<IClientListService>();

            ListResult<ClientListItem> result =
                await service.GetClientsAsync(new ListQuery($"{tag} CLIENT EPSILON".ToUpperInvariant(),
                    Pagination.From(1, 10)));

            Assert.Single(result.Items);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Should_ReturnClientsOrderedByName_When_GetClientsWithNoFilter(string? filter)
    {
        string tag = Guid.NewGuid().ToString("N");
        var first = MakeClient(tag, "alpha2");
        var tied = MakeClient(tag, "beta");
        tied.ClientName = first.ClientName;
        await SeedAsync(MakeClient(tag, "zeta"), tied, first);

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientListService service = sp.GetRequiredService<IClientListService>();

            ListResult<ClientListItem> result =
                await service.GetClientsAsync(new ListQuery(filter, Pagination.From(1, 200)));

            Assert.Equal([first.ClientId, tied.ClientId, $"{tag}-client-zeta"],
                result.Items.Select(x => x.ClientId.ToString()).Where(id => id.StartsWith(tag, StringComparison.Ordinal)));
        });
    }

    [Fact]
    public async Task Should_ReturnCorrectPageAndTotalCount_When_GetClientsWithPagination()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(
            MakeClient(tag, "1"), MakeClient(tag, "2"), MakeClient(tag, "3"),
            MakeClient(tag, "4"), MakeClient(tag, "5"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientListService service = sp.GetRequiredService<IClientListService>();

            ListResult<ClientListItem>
                result = await service.GetClientsAsync(new ListQuery(tag, Pagination.From(2, 2)));

            Assert.Equal(2, result.Items.Count);
            Assert.Equal(5, result.TotalCount);
            Assert.Equal(2, result.PageNumber);
        });
    }

    [Fact]
    public async Task Should_MapEnabledFalse_When_GetClientsWithClientDisabled()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(tag, "off", false));

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientListService service = sp.GetRequiredService<IClientListService>();

            ListResult<ClientListItem> result =
                await service.GetClientsAsync(new ListQuery(tag, Pagination.From(1, 10)));

            Assert.False(Assert.Single(result.Items).Enabled);
        });
    }

    [Theory]
    [InlineData("authorization_code", "Authorization Code")]
    [InlineData("client_credentials", "Client Credentials")]
    [InlineData("hybrid", "Hybrid")]
    [InlineData("implicit", "Implicit")]
    public async Task Should_DeriveClientTypeFromGrantType_When_GetClients(string grantType, string expectedType)
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(tag, "type", grantType: grantType));

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientListService service = sp.GetRequiredService<IClientListService>();

            ListResult<ClientListItem> result =
                await service.GetClientsAsync(new ListQuery(tag, Pagination.From(1, 10)));

            Assert.Equal(expectedType, Assert.Single(result.Items).ClientType);
        });
    }

    [Fact]
    public async Task Should_SelectFirstInsertedGrantType_When_ClientHasMultipleGrantTypes()
    {
        var tag = Guid.NewGuid().ToString("N");
        var client = MakeClient(tag, "multiple-grants");
        client.AllowedGrantTypes.Add(new ClientGrantType { GrantType = "client_credentials" });
        await SeedAsync(client);

        var capture = _factory.ConfigurationCommands.BeginCapture();

        await _factory.RunInScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<IClientListService>();

            var result = await service.GetClientsAsync(new ListQuery(tag, Pagination.From(1, 10)));

            Assert.Equal("Authorization Code", Assert.Single(result.Items).ClientType);
        });

        Assert.Equal(2, capture.ReadCount);
    }

    [Fact]
    public async Task Should_ReturnEmptyResultWithZeroTotalCount_When_GetClientsWithNoMatchingClients()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientListService service = sp.GetRequiredService<IClientListService>();

            ListResult<ClientListItem> result =
                await service.GetClientsAsync(new ListQuery(tag, Pagination.From(1, 10)));

            Assert.Empty(result.Items);
            Assert.Equal(0, result.TotalCount);
        });
    }

    [Fact]
    public async Task Should_MatchPrefixOnClientIdAndClientNameAndExcludeMidString_When_GetClientsWithFilter()
    {
        string tag = Guid.NewGuid().ToString("N");
        Client idMatch = MakeClient(tag, "id-only");
        idMatch.ClientId = $"{tag}-prefix-client";
        idMatch.ClientName = "Unrelated Display";

        Client nameMatch = MakeClient(tag, "name-only");
        nameMatch.ClientId = $"unrelated-{tag}-mid";
        nameMatch.ClientName = $"{tag} Prefix Display";

        Client midStringOnly = MakeClient(tag, "mid-only");
        midStringOnly.ClientId = $"other-{tag}-suffix";
        midStringOnly.ClientName = $"Other {tag} Suffix";

        await SeedAsync(idMatch, nameMatch, midStringOnly);

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientListService service = sp.GetRequiredService<IClientListService>();

            ListResult<ClientListItem> idResult =
                await service.GetClientsAsync(new ListQuery($"  {tag.ToUpperInvariant()}-PREFIX  ", Pagination.From(1, 10)));
            Assert.Equal(idMatch.ClientId, Assert.Single(idResult.Items).ClientId);

            ListResult<ClientListItem> nameResult =
                await service.GetClientsAsync(new ListQuery($"  {tag.ToUpperInvariant()} PREFIX  ", Pagination.From(1, 10)));
            Assert.Equal(nameMatch.ClientId, Assert.Single(nameResult.Items).ClientId);

            ListResult<ClientListItem> midResult =
                await service.GetClientsAsync(new ListQuery(tag, Pagination.From(1, 10)));
            Assert.Equal(2, midResult.TotalCount);
            Assert.DoesNotContain(midResult.Items, item => item.ClientId == midStringOnly.ClientId);
        });
    }

    [Fact]
    public async Task Should_EmitPrefixLikeWithoutLeadingWildcardAndEscapeWildcards_When_GetClientsWithFilter()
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
            var service = new ClientListService(interceptedDb);

            await service.GetClientsAsync(new ListQuery("  app%_[]  ", Pagination.From(1, 20)));

            Assert.Equal(2, capture.Commands.Count);
            ListQuerySqlCaptureInterceptor.AssertAllLikePatternsArePrefixOnly(
                capture.Commands,
                expectedPattern: "app[%][_][[][]]%");
        });
    }
}