using Microsoft.Extensions.Time.Testing;
using Sales.Modules.Catalog;
using Sales.Modules.Orders;

namespace Sales.Api.UnitTests;

public sealed class OrderStoreTests
{
    [Fact]
    public void CreateAndListForUser_UsesTimeProvider_AndIsolatesCustomers()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
        var store = new InMemoryOrderStore(fakeTime);

        OrderSummary first = store.Create("alice", InMemoryCatalogStore.StarterPackId, "Starter", 2, 49.00m);
        fakeTime.Advance(TimeSpan.FromMinutes(5));
        OrderSummary second = store.Create("bob", InMemoryCatalogStore.ProLicenseId, "Pro", 1, 149.00m);
        fakeTime.Advance(TimeSpan.FromMinutes(5));
        OrderSummary third = store.Create("alice", InMemoryCatalogStore.ProLicenseId, "Pro", 3, 149.00m);

        Assert.Equal(98.00m, first.TotalPrice);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero), first.CreatedAtUtc);

        IReadOnlyList<OrderSummary> aliceOrders = store.ListForUser("alice", includeAll: false);
        Assert.Equal([third.Id, first.Id], aliceOrders.Select(o => o.Id).ToArray());

        IReadOnlyList<OrderSummary> allOrders = store.ListForUser("admin", includeAll: true);
        Assert.Equal([third.Id, second.Id, first.Id], allOrders.Select(o => o.Id).ToArray());
    }
}
