using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Orders;
using Testcontainers.MsSql;

namespace Sales.Platform.IntegrationTests;

/// <summary>
///     Starts one SQL Server container for the class. Set <c>TASK_SQLSERVER_CONNECTION_STRING_TEMPLATE</c>,
///     with a <c>{database}</c> placeholder, to use an existing server instead.
/// </summary>
public sealed class OrderingSqlServerFixture : IAsyncLifetime
{
    private MsSqlContainer? _container;
    private string? _template = Environment.GetEnvironmentVariable("TASK_SQLSERVER_CONNECTION_STRING_TEMPLATE");

    public async Task InitializeAsync()
    {
        if (!string.IsNullOrWhiteSpace(_template))
            return;

        _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2025-latest").Build();
        await _container.StartAsync();
        _template = new SqlConnectionStringBuilder(_container.GetConnectionString())
        {
            InitialCatalog = "{database}",
            TrustServerCertificate = true
        }.ConnectionString;
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    public string ConnectionStringFor(string database) => _template!.Replace("{database}", database, StringComparison.Ordinal);
}

/// <summary>
///     Covers what SQLite cannot show: the committed migrations, SQL Server's text comparison, concurrent
///     inserts, and data that outlives the application.
/// </summary>
public sealed class OrderingSqlServerTests(OrderingSqlServerFixture sqlServer)
    : IClassFixture<OrderingSqlServerFixture>, IAsyncLifetime
{
    private readonly string _connectionString = sqlServer.ConnectionStringFor($"Ordering_{Guid.NewGuid():N}");

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using OrderingDbContext db = CreateContext();
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Should_KeepItemsAndOrders_When_ApplicationRestarts()
    {
        CatalogItemSummary? item;
        OrderSummary? order;
        await using (WebApplicationFactory<SalesApiEntryPoint> firstRun = CreateFactory("Development"))
        {
            using HttpClient admin = CreateClient(firstRun, "admin|api|SysAdmin");
            using HttpResponseMessage itemResponse = await admin.PostAsJsonAsync(
                "/api/v1/catalog/items",
                new CreateCatalogItemRequest("SKU-400", "Added item", 12.34m));
            item = await itemResponse.Content.ReadFromJsonAsync<CatalogItemSummary>();

            using HttpClient alice = CreateClient(firstRun, "alice|api");
            using HttpResponseMessage orderResponse = await alice.PostAsJsonAsync(
                "/api/v1/orders",
                new CreateOrderRequest(item!.Id, 3));
            order = await orderResponse.Content.ReadFromJsonAsync<OrderSummary>();
        }

        await using WebApplicationFactory<SalesApiEntryPoint> secondRun = CreateFactory("Development");
        using HttpClient client = CreateClient(secondRun, "alice|api");

        List<CatalogItemSummary>? items = await client.GetFromJsonAsync<List<CatalogItemSummary>>("/api/v1/catalog/items");
        List<OrderSummary>? orders = await client.GetFromJsonAsync<List<OrderSummary>>("/api/v1/orders");

        Assert.Equal(["SKU-100", "SKU-200", "SKU-300", "SKU-400"], items!.Select(i => i.Sku));
        Assert.Equal(item, items![^1]);
        Assert.Equal(37.02m, order!.TotalPrice);
        Assert.Equal(order, Assert.Single(orders!));
    }

    [Fact]
    public async Task Should_CreateItemOnce_When_RequestsWithTheSameSkuRace()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateFactory("Development");
        using HttpClient admin = CreateClient(factory, "admin|api|SysAdmin");

        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => admin.PostAsJsonAsync(
            "/api/v1/catalog/items",
            new CreateCatalogItemRequest(i % 2 == 0 ? "sku-race" : "SKU-RACE", $"Item {i}", 1m))));

        HttpStatusCode[] statuses = responses.Select(response => response.StatusCode).ToArray();
        foreach (HttpResponseMessage response in responses)
            response.Dispose();

        Assert.Single(statuses, HttpStatusCode.Created);
        Assert.Equal(11, statuses.Count(status => status == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Should_ReportDuplicate_When_SkuIsInsertedAfterTheFirstCheck()
    {
        await MigrateAsync();
        await using OrderingDbContext other = CreateContext();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString)
            .AddInterceptors(new BeforeSaveInterceptor(() => new CatalogStore(other).TryAddAsync("SKU-RACE", "Winner", 1m)))
            .Options);
        var store = new CatalogStore(db);

        CatalogCreateResult result = await store.TryAddAsync("SKU-RACE", "Loser", 2m);

        Assert.True(result.IsDuplicateSku);
        Assert.Equal("Winner", Assert.Single((await store.ListAsync(limit: 10)).Items).Name);
    }

    [Fact]
    public async Task Should_SeparateCustomers_When_SubjectIdsDifferOnlyByCase()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var store = new OrderStore(db, TimeProvider.System);
        OrderSummary lower = await store.CreateAsync("customer-a", Guid.NewGuid(), "Item", 1, 1m);
        await store.CreateAsync("CUSTOMER-A", Guid.NewGuid(), "Item", 1, 1m);

        OrderPage page = await store.ListForUserAsync("customer-a", includeAll: false);

        Assert.Equal(lower, Assert.Single(page.Items));
    }

    [Fact]
    public async Task Should_ListEveryRowOnceInOrder_When_FollowingCursors()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var catalog = new CatalogStore(db);
        // Punctuation and digits sort differently under SQL Server's default collation.
        string[] skus = ["A-1", "A1", "A_1", "AB", "A-B", "10", "9"];
        foreach (string sku in skus)
            await catalog.TryAddAsync(sku, "Item", 1m);

        var orders = new OrderStore(db, new FixedTimeProvider());
        List<Guid> created = [];
        for (int i = 0; i < 5; i++)
            created.Add((await orders.CreateAsync("alice", Guid.NewGuid(), "Item", 1, 1m)).Id);

        List<string> listedSkus = [];
        string? cursor = null;
        do
        {
            CatalogPage page = await catalog.ListAsync(limit: 2, cursor);
            listedSkus.AddRange(page.Items.Select(item => item.Sku));
            cursor = page.NextCursor;
        } while (cursor is not null && listedSkus.Count < 100);

        List<Guid> listedOrders = [];
        do
        {
            OrderPage page = await orders.ListForUserAsync("alice", includeAll: false, limit: 2, cursor);
            listedOrders.AddRange(page.Items.Select(order => order.Id));
            cursor = page.NextCursor;
        } while (cursor is not null && listedOrders.Count < 100);

        Assert.Equal(skus.Order(StringComparer.Ordinal), listedSkus);
        Assert.Equal(created.AsEnumerable().Reverse(), listedOrders);
    }

    [Fact]
    public async Task Should_RefuseToStartUntilMigrated_When_NotInDevelopment()
    {
        await using (WebApplicationFactory<SalesApiEntryPoint> unmigrated = CreateFactory("Production"))
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => unmigrated.CreateClient());
            Assert.Contains("InitialCreate", error.Message);
            Assert.Contains("'ordering' migration bundle", error.Message);
        }

        await MigrateAsync();

        await using WebApplicationFactory<SalesApiEntryPoint> migrated = CreateFactory("Production");
        using HttpClient client = migrated.CreateClient();
        List<CatalogItemSummary>? items = await client.GetFromJsonAsync<List<CatalogItemSummary>>("/api/v1/catalog/items");
        Assert.Empty(items!);
    }

    [Fact]
    public void Should_HaveAMigrationForEveryModelChange()
    {
        using OrderingDbContext db = CreateContext();
        Assert.False(db.Database.HasPendingModelChanges());
    }

    private OrderingDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<OrderingDbContext>().UseSqlServer(_connectionString).Options);

    private async Task MigrateAsync()
    {
        await using OrderingDbContext db = CreateContext();
        await db.Database.MigrateAsync();
    }

    private WebApplicationFactory<SalesApiEntryPoint> CreateFactory(string environment) =>
        new WebApplicationFactory<SalesApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("AllowedHosts", "localhost");
            builder.UseSetting("ConnectionStrings:OrderingDb", _connectionString);
            builder.UseTestAuthentication();
        });

    private static HttpClient CreateClient(WebApplicationFactory<SalesApiEntryPoint> factory, string identity)
    {
        HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, identity);
        return client;
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class BeforeSaveInterceptor(Func<Task> action) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await action();
            return result;
        }
    }
}
