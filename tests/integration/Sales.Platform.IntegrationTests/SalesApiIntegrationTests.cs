using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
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
using Xunit.Abstractions;

namespace Sales.Platform.IntegrationTests;

public sealed class SalesApiIntegrationTests(ITestOutputHelper output)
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

    [Fact]
    public async Task Should_EnforceDefaultLimitAndPaginateAllItemsInAscendingSkuOrder_When_CatalogEndpoint()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient adminClient = factory.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "admin|api|SysAdmin");
        using HttpClient publicClient = factory.CreateClient();

        // Seed 60 additional items (total 63 items > DefaultPageLimit 50)
        for (int i = 0; i < 60; i++)
        {
            using HttpResponseMessage createResp = await adminClient.PostAsJsonAsync(
                "/api/v1/catalog/items",
                new { Sku = $"SKU-P{i:D3}", Name = $"Paginated Item {i}", UnitPrice = 10m + i });
            Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        }

        // Default call returns at most 50 items and emits X-Next-Cursor
        using HttpResponseMessage defaultResp = await publicClient.GetAsync("/api/v1/catalog/items");
        Assert.Equal(HttpStatusCode.OK, defaultResp.StatusCode);
        List<CatalogItemSummary>? firstPage = await defaultResp.Content.ReadFromJsonAsync<List<CatalogItemSummary>>();
        Assert.NotNull(firstPage);
        Assert.Equal(CatalogEndpoints.DefaultPageLimit, firstPage!.Count);
        string firstCursor = Assert.Single(defaultResp.Headers.GetValues(CatalogEndpoints.NextCursorHeaderName));

        // Follow cursor to collect remaining items
        using HttpResponseMessage secondResp = await publicClient.GetAsync(
            $"/api/v1/catalog/items?cursor={Uri.EscapeDataString(firstCursor)}");
        Assert.Equal(HttpStatusCode.OK, secondResp.StatusCode);
        List<CatalogItemSummary>? secondPage = await secondResp.Content.ReadFromJsonAsync<List<CatalogItemSummary>>();
        Assert.NotNull(secondPage);
        Assert.Equal(13, secondPage!.Count);
        Assert.False(secondResp.Headers.Contains(CatalogEndpoints.NextCursorHeaderName));

        string[] allSkus = firstPage.Concat(secondPage).Select(i => i.Sku).ToArray();
        Assert.Equal(63, allSkus.Length);
        Assert.Equal(63, allSkus.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        for (int i = 1; i < allSkus.Length; i++)
            Assert.True(StringComparer.OrdinalIgnoreCase.Compare(allSkus[i - 1], allSkus[i]) < 0);

        // Order creation succeeds for an item on page 2 (beyond the first 50 items)
        using HttpClient aliceClient = factory.CreateClient();
        aliceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "alice|api");
        CatalogItemSummary page2Item = secondPage[^1];
        using HttpResponseMessage orderResp = await aliceClient.PostAsJsonAsync(
            "/api/v1/orders",
            new CreateOrderRequest(page2Item.Id, 2));
        Assert.Equal(HttpStatusCode.Created, orderResp.StatusCode);
        OrderSummary? createdOrder = await orderResp.Content.ReadFromJsonAsync<OrderSummary>();
        Assert.NotNull(createdOrder);
        Assert.Equal(page2Item.Id, createdOrder!.CatalogItemId);
    }

    [Theory]
    [InlineData("/api/v1/catalog/items?limit=0")]
    [InlineData("/api/v1/catalog/items?limit=-5")]
    [InlineData("/api/v1/catalog/items?limit=201")]
    [InlineData("/api/v1/catalog/items?limit=abc")]
    [InlineData("/api/v1/catalog/items?limit=")]
    [InlineData("/api/v1/catalog/items?cursor=not-a-valid-cursor!")]
    [InlineData("/api/v1/catalog/items?cursor=")]
    public async Task Should_ReturnBadRequestForInvalidLimitOrCursor_When_CatalogEndpoint(string requestUrl)
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(requestUrl);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Should_RequestBoundedPagesAndFollowNextCursor_When_SalesPublicApiClient()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient httpClient = factory.CreateClient();

        var apiClient = new SalesPublicApiClient(httpClient);
        ApiCallResult<CatalogPageDto> page1 = await apiClient.GetCatalogPageAsync(limit: 2, cancellationToken: CancellationToken.None);
        Assert.True(page1.Succeeded);
        Assert.Equal(2, page1.Value!.Items.Count);
        Assert.NotNull(page1.Value.NextCursor);

        ApiCallResult<CatalogPageDto> page2 = await apiClient.GetCatalogPageAsync(
            limit: 2,
            cursor: page1.Value.NextCursor,
            cancellationToken: CancellationToken.None);
        Assert.True(page2.Succeeded);
        Assert.Single(page2.Value!.Items);
        Assert.Null(page2.Value.NextCursor);
    }

    [Fact]
    [Trait("Category", "Benchmark")]
    public async Task Should_BoundPayloadAndResponseTime_When_BenchmarkingOneThousandCatalogItemsHttp()
    {
        const int totalItems = 1_000;
        const int iterations = 100;

        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient adminClient = factory.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "admin|api|SysAdmin");
        using HttpClient publicClient = factory.CreateClient();

        List<CatalogItemSummary> allItems = [];
        for (int i = 0; i < totalItems - 3; i++)
        {
            using HttpResponseMessage resp = await adminClient.PostAsJsonAsync(
                "/api/v1/catalog/items",
                new { Sku = $"SKU-B{i:D5}", Name = $"Benchmark Product {i:D5}", UnitPrice = 29.99m + (i % 50) });
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        }

        // Collect all 1,000 items to compute exact baseline full-catalog JSON payload size
        string? cursor = null;
        do
        {
            string url = cursor is null
                ? "/api/v1/catalog/items?limit=200"
                : $"/api/v1/catalog/items?limit=200&cursor={Uri.EscapeDataString(cursor)}";
            using HttpResponseMessage resp = await publicClient.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            allItems.AddRange((await resp.Content.ReadFromJsonAsync<List<CatalogItemSummary>>())!);
            cursor = resp.Headers.TryGetValues(CatalogEndpoints.NextCursorHeaderName, out IEnumerable<string>? values)
                ? values.FirstOrDefault()
                : null;
        } while (cursor is not null);

        Assert.Equal(totalItems, allItems.Count);
        byte[] baselineFullPayload = JsonSerializer.SerializeToUtf8Bytes(
            allItems,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        // Warm up endpoint
        using (HttpResponseMessage warm = await publicClient.GetAsync("/api/v1/catalog/items"))
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);

        // Measure baseline serialization + sorting equivalent vs paginated HTTP endpoint
        var baselineSw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            CatalogItemSummary[] sorted = allItems.OrderBy(x => x.Sku, StringComparer.OrdinalIgnoreCase).ToArray();
            _ = JsonSerializer.SerializeToUtf8Bytes(sorted, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        baselineSw.Stop();

        long pagedPayloadBytes = 0;
        var postFixSw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            using HttpResponseMessage resp = await publicClient.GetAsync("/api/v1/catalog/items");
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            byte[] body = await resp.Content.ReadAsByteArrayAsync();
            pagedPayloadBytes = body.Length;
        }
        postFixSw.Stop();

        output.WriteLine($"HTTP GET /api/v1/catalog/items benchmark ({totalItems:N0} items, {iterations}x):");
        output.WriteLine($"  Baseline (1,000 items, sort+serialize) : {baselineSw.Elapsed.TotalMilliseconds:F2} ms, {baselineFullPayload.Length:N0} bytes/response");
        output.WriteLine($"  Post-fix (50 items, full HTTP call)    : {postFixSw.Elapsed.TotalMilliseconds:F2} ms, {pagedPayloadBytes:N0} bytes/response");

        Assert.True(
            pagedPayloadBytes * 15 < baselineFullPayload.Length,
            $"Expected paginated payload ({pagedPayloadBytes} bytes) to be >15x smaller than baseline ({baselineFullPayload.Length} bytes).");
    }

    [Fact]
    public async Task Should_ReturnUnauthorized_When_OrdersGetEndpointsLackSubClaim()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "|api");

        using HttpResponseMessage listResponse = await client.GetAsync("/api/v1/orders");
        Assert.Equal(HttpStatusCode.Unauthorized, listResponse.StatusCode);

        using HttpResponseMessage getByIdResponse = await client.GetAsync($"/api/v1/orders/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.Unauthorized, getByIdResponse.StatusCode);
    }

    [Fact]
    public async Task Should_ReturnBothValidationErrorKeys_When_OrdersLimitAndCursorAreBothInvalid()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "alice|api");

        using HttpResponseMessage response = await client.GetAsync("/api/v1/orders?limit=0&cursor=not-a-valid-cursor");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using JsonDocument payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement errors = payload.RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty("limit", out _));
        Assert.True(errors.TryGetProperty("cursor", out _));
    }

    [Fact]
    public async Task Should_ReturnBadRequest_When_OrderQuantityExceedsMaxQuantity()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "alice|api");

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/v1/orders",
            new CreateOrderRequest(Guid.Parse("11111111-1111-1111-1111-111111111101"), OrdersEndpoints.MaxQuantity + 1));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using JsonDocument payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement errors = payload.RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty(nameof(CreateOrderRequest.Quantity), out _));
    }

    [Fact]
    public async Task Should_ReturnBadRequest_When_OrderCatalogItemIsUnknown()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateAuthenticatedFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "alice|api");

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/v1/orders",
            new CreateOrderRequest(Guid.NewGuid(), 1));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using JsonDocument payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement errors = payload.RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty(nameof(CreateOrderRequest.CatalogItemId), out _));
    }
}
