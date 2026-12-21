using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sales.Api;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Orders;
using Sales.Web.Services;

namespace Sales.Platform.IntegrationTests;

public sealed class SalesApiIntegrationTests
{
    private static WebApplicationFactory<SalesApiEntryPoint> CreateAuthenticatedFactory() =>
        new WebApplicationFactory<SalesApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureTestServices(services =>
            {
                services
                    .AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                        options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
            });
        });

    [Fact]
    public async Task Should_BePubliclyAccessible_When_InfoAndCatalogItems()
    {
        await using var factory = new WebApplicationFactory<SalesApiEntryPoint>()
            .WithWebHostBuilder(b => b.UseEnvironment("Development"));
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage infoResponse = await client.GetAsync("/api/v1/info");
        Assert.Equal(HttpStatusCode.OK, infoResponse.StatusCode);
        string infoJson = await infoResponse.Content.ReadAsStringAsync();
        Assert.Contains("Catalog", infoJson);
        Assert.Contains("Orders", infoJson);

        using HttpResponseMessage catalogResponse = await client.GetAsync("/api/v1/catalog/items");
        Assert.Equal(HttpStatusCode.OK, catalogResponse.StatusCode);
        List<CatalogItemSummary>? items = await catalogResponse.Content.ReadFromJsonAsync<List<CatalogItemSummary>>();
        Assert.NotNull(items);
        Assert.True(items!.Count >= 3);
    }

    [Fact]
    public async Task Should_RequireAuthentication_When_OrdersAndCatalogMutations()
    {
        await using var factory = new WebApplicationFactory<SalesApiEntryPoint>()
            .WithWebHostBuilder(b => b.UseEnvironment("Development"));
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage ordersResponse = await client.GetAsync("/api/v1/orders");
        Assert.Equal(HttpStatusCode.Unauthorized, ordersResponse.StatusCode);

        using HttpResponseMessage createItemResponse = await client.PostAsJsonAsync(
            "/api/v1/catalog/items",
            new { Sku = "SKU-999", Name = "Unauthorized Item", UnitPrice = 10m });
        Assert.Equal(HttpStatusCode.Unauthorized, createItemResponse.StatusCode);
    }

    [Fact]
    public async Task Should_CreateAndListOrder_When_AuthenticatedUserWithApiScope()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient aliceClient = factory.CreateClient();
        aliceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "alice|api");

        List<CatalogItemSummary>? items = await aliceClient.GetFromJsonAsync<List<CatalogItemSummary>>("/api/v1/catalog/items");
        Assert.NotNull(items);
        Guid catalogItemId = items![0].Id;

        using HttpResponseMessage createOrderResponse = await aliceClient.PostAsJsonAsync(
            "/api/v1/orders",
            new CreateOrderRequest(catalogItemId, 2));
        Assert.Equal(HttpStatusCode.Created, createOrderResponse.StatusCode);

        OrderSummary? createdOrder = await createOrderResponse.Content.ReadFromJsonAsync<OrderSummary>();
        Assert.NotNull(createdOrder);
        Assert.Equal("alice", createdOrder!.CustomerSubjectId);
        Assert.Equal(items[0].UnitPrice * 2, createdOrder.TotalPrice);

        List<OrderSummary>? aliceOrders = await aliceClient.GetFromJsonAsync<List<OrderSummary>>("/api/v1/orders");
        Assert.Contains(aliceOrders!, o => o.Id == createdOrder.Id);

    }

    [Fact]
    public async Task Should_GetForbiddenOnOrders_When_AuthenticatedUserWithoutApiScope()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "alice|profile");

        using HttpResponseMessage response = await client.GetAsync("/api/v1/orders");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 3)]
    public async Task Should_PaginateOnlyVisibleOrders_When_OrdersEndpoint(bool admin, int limit)
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient aliceClient = factory.CreateClient();
        aliceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "alice|api");
        using HttpClient bobClient = factory.CreateClient();
        bobClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "bob|api");
        using HttpClient adminClient = factory.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "admin|api|SysAdmin");

        List<CatalogItemSummary>? items = await aliceClient.GetFromJsonAsync<List<CatalogItemSummary>>("/api/v1/catalog/items");
        Assert.NotNull(items);
        Guid catalogItemId = items![0].Id;

        List<Guid> aliceIds = [];
        for (int i = 0; i < 5; i++)
        {
            using HttpResponseMessage resp = await aliceClient.PostAsJsonAsync("/api/v1/orders", new CreateOrderRequest(catalogItemId, i + 1));
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            OrderSummary? created = await resp.Content.ReadFromJsonAsync<OrderSummary>();
            aliceIds.Add(created!.Id);
        }

        List<Guid> bobIds = [];
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage resp = await bobClient.PostAsJsonAsync("/api/v1/orders", new CreateOrderRequest(catalogItemId, i + 1));
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            OrderSummary? created = await resp.Content.ReadFromJsonAsync<OrderSummary>();
            bobIds.Add(created!.Id);
        }

        var client = admin ? adminClient : aliceClient;
        var expected = admin ? aliceIds.Concat(bobIds) : aliceIds;
        List<Guid> collected = [];
        string? cursor = null;
        int pages = 0;
        do
        {
            string url = $"/api/v1/orders?limit={limit}";
            if (cursor is not null) url += $"&cursor={Uri.EscapeDataString(cursor)}";
            using var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var itemsOnPage = await response.Content.ReadFromJsonAsync<List<OrderSummary>>();
            Assert.NotNull(itemsOnPage);
            Assert.InRange(itemsOnPage.Count, 1, limit);
            if (!admin) Assert.All(itemsOnPage, order => Assert.Equal("alice", order.CustomerSubjectId));
            collected.AddRange(itemsOnPage.Select(order => order.Id));
            cursor = response.Headers.TryGetValues(OrdersEndpoints.NextCursorHeaderName, out var values)
                ? Assert.Single(values) : null;
            Assert.InRange(++pages, 1, 3);
        } while (cursor is not null);

        Assert.Equal(3, pages);
        Assert.Equal(expected.Reverse(), collected);
    }

    [Theory]
    [InlineData("/api/v1/orders?limit=0")]
    [InlineData("/api/v1/orders?limit=-5")]
    [InlineData("/api/v1/orders?limit=201")]
    [InlineData("/api/v1/orders?limit=abc")]
    [InlineData("/api/v1/orders?limit=")]
    [InlineData("/api/v1/orders?cursor=not-a-valid-cursor")]
    [InlineData("/api/v1/orders?cursor=")]
    public async Task Should_ReturnBadRequestForInvalidLimitOrCursor_When_OrdersEndpoint(string requestUrl)
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient aliceClient = factory.CreateClient();
        aliceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "alice|api");

        using HttpResponseMessage response = await aliceClient.GetAsync(requestUrl);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Should_RequestBoundedPagesAndFollowNextCursor_When_SalesAuthorizedApiClient()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient httpClient = factory.CreateClient();
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "alice|api");

        List<CatalogItemSummary>? items = await httpClient.GetFromJsonAsync<List<CatalogItemSummary>>("/api/v1/catalog/items");
        Assert.NotNull(items);
        Guid catalogItemId = items![0].Id;

        var apiClient = new SalesAuthorizedApiClient(httpClient);
        for (int i = 0; i < 3; i++)
        {
            ApiCallResult<OrderDto> created = await apiClient.CreateOrderAsync(
                new CreateOrderDto(catalogItemId, i + 1),
                CancellationToken.None);
            Assert.True(created.Succeeded);
        }

        ApiCallResult<IReadOnlyList<OrderDto>> defaultPage = await apiClient.GetOrdersAsync(CancellationToken.None);
        Assert.True(defaultPage.Succeeded);
        Assert.Equal(3, defaultPage.Value!.Count);

        ApiCallResult<OrderPageDto> page1 = await apiClient.GetOrdersPageAsync(limit: 2, cancellationToken: CancellationToken.None);
        Assert.True(page1.Succeeded);
        Assert.Equal(2, page1.Value!.Items.Count);
        Assert.NotNull(page1.Value.NextCursor);

        ApiCallResult<OrderPageDto> page2 = await apiClient.GetOrdersPageAsync(
            limit: 2,
            cursor: page1.Value.NextCursor,
            cancellationToken: CancellationToken.None);
        Assert.True(page2.Succeeded);
        Assert.Single(page2.Value!.Items);
        Assert.Null(page2.Value.NextCursor);
    }

    [Fact]
    public async Task Should_GetForbiddenOnCatalogCreation_When_AuthenticatedUserWithoutSysAdminRole()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "alice|api");

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/v1/catalog/items",
            new { Sku = "SKU-FORBID-1", Name = "Customer Injected Item", UnitPrice = 0.01m });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        List<CatalogItemSummary>? items = await client.GetFromJsonAsync<List<CatalogItemSummary>>("/api/v1/catalog/items");
        Assert.NotNull(items);
        Assert.DoesNotContain(items!, item => item.Sku == "SKU-FORBID-1");
    }

    [Fact]
    public async Task Should_GetForbiddenOnCatalogCreation_When_SysAdminWithoutApiScope()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "admin|profile|SysAdmin");

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/v1/catalog/items",
            new { Sku = "SKU-FORBID-2", Name = "No Scope Item", UnitPrice = 15m });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Should_CreateCatalogItem_When_SysAdminWithApiScope()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "admin|api|SysAdmin");

        using HttpResponseMessage createResponse = await client.PostAsJsonAsync(
            "/api/v1/catalog/items",
            new { Sku = "SKU-ADMIN-1", Name = "Admin Created Item", UnitPrice = 49.99m });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        CatalogItemSummary? created = await createResponse.Content.ReadFromJsonAsync<CatalogItemSummary>();
        Assert.NotNull(created);
        Assert.Equal("SKU-ADMIN-1", created!.Sku);
        Assert.Equal("Admin Created Item", created.Name);
        Assert.Equal(49.99m, created.UnitPrice);

        using HttpResponseMessage getResponse = await client.GetAsync($"/api/v1/catalog/items/{created.Id}");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "TestBearer";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization.FirstOrDefault(), out AuthenticationHeaderValue? header) ||
                !string.Equals(header.Scheme, SchemeName, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(header.Parameter))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            string[] parts = header.Parameter.Split('|', 3);
            string sub = parts[0];
            string scope = parts.Length > 1 ? parts[1] : string.Empty;
            string rolesPart = parts.Length > 2 ? parts[2] : string.Empty;

            List<Claim> claims =
            [
                new Claim("name", sub),
                new Claim("scope", scope)
            ];

            if (sub.Length > 0) claims.Add(new Claim("sub", sub));

            foreach (string role in rolesPart.Split(['+', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                claims.Add(new Claim("role", role));

            var identity = new ClaimsIdentity(claims, SchemeName, nameType: "name", roleType: "role");

            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    [Theory]
    [InlineData("/api/v1/orders")]
    [InlineData("/api/v1/catalog/items")]
    public async Task Should_ReturnNotFound_When_UnknownItem(string path)
    {
        await using var factory = CreateAuthenticatedFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, "alice|api");
        using var result = await client.GetAsync($"{path}/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, result.StatusCode);
    }

    [Theory]
    [InlineData("alice|api", 0, HttpStatusCode.BadRequest)]
    [InlineData("|api", 1, HttpStatusCode.Unauthorized)]
    public async Task Should_RejectRequest_When_InvalidOrder(string identity, int quantity, HttpStatusCode expected)
    {
        await using var factory = CreateAuthenticatedFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, identity);
        using var result = await client.PostAsJsonAsync("/api/v1/orders", new CreateOrderRequest(Guid.Parse("11111111-1111-1111-1111-111111111101"), quantity));
        Assert.Equal(expected, result.StatusCode);
    }

    [Theory]
    [InlineData("alice|api", HttpStatusCode.OK)]
    [InlineData("admin|api|SysAdmin", HttpStatusCode.OK)]
    [InlineData("bob|api", HttpStatusCode.Forbidden)]
    public async Task Should_EnforceOwnership_When_OrderLookup(string identity, HttpStatusCode expected)
    {
        await using var factory = CreateAuthenticatedFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, "alice|api");
        using var created = await client.PostAsJsonAsync("/api/v1/orders", new CreateOrderRequest(Guid.Parse("11111111-1111-1111-1111-111111111101"), 1));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var order = await created.Content.ReadFromJsonAsync<OrderSummary>();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, identity);
        using var found = await client.GetAsync($"/api/v1/orders/{order!.Id}");
        Assert.Equal(expected, found.StatusCode);
        if (expected == HttpStatusCode.OK)
            Assert.Equal(order, await found.Content.ReadFromJsonAsync<OrderSummary>());
    }

    [Fact]
    public async Task Should_RejectInvalidInput_When_CatalogCreation()
    {
        await using var factory = CreateAuthenticatedFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, "admin|api|SysAdmin");
        using var response = await client.PostAsJsonAsync("/api/v1/catalog/items", new { Sku = "", Name = "", UnitPrice = -1m });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("errors", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Should_RejectDuplicateSku_When_CatalogCreation()
    {
        await using var factory = CreateAuthenticatedFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, "admin|api|SysAdmin");
        var item = new { Sku = "SKU-REPEAT", Name = "Item", UnitPrice = 5m };
        using var first = await client.PostAsJsonAsync("/api/v1/catalog/items", item);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        using var duplicate = await client.PostAsJsonAsync("/api/v1/catalog/items", item);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [Fact]
    public async Task Should_ReturnDistinctRolesAndScopes_When_Me()
    {
        await using var factory = CreateAuthenticatedFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, "alice|api|SysAdmin+SysAdmin");
        var me = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/me");
        Assert.Equal("alice", me.GetProperty("sub").GetString());
        Assert.Equal("alice", me.GetProperty("name").GetString());
        Assert.Equal("SysAdmin", Assert.Single(me.GetProperty("roles").EnumerateArray()).GetString());
        Assert.Equal("api", Assert.Single(me.GetProperty("scopes").EnumerateArray()).GetString());
    }
}
