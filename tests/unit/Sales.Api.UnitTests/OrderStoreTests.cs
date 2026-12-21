using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Orders;
using Xunit.Abstractions;

namespace Sales.Api.UnitTests;

public sealed class OrderStoreTests(ITestOutputHelper output)
{
    [Fact]
    public void Should_UseTimeProviderAndIsolateCustomers_When_CreateAndListForUser()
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

        IReadOnlyList<OrderSummary> aliceOrders = store.ListForUser("alice", includeAll: false, limit: 10).Items;
        Assert.Equal([third.Id, first.Id], aliceOrders.Select(o => o.Id).ToArray());

        IReadOnlyList<OrderSummary> allOrders = store.ListForUser("admin", includeAll: true, limit: 10).Items;
        Assert.Equal([third.Id, second.Id, first.Id], allOrders.Select(o => o.Id).ToArray());
    }

    private static (InMemoryOrderStore Store, List<OrderSummary> Alice, List<OrderSummary> Bob) CreatePagedStore()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
        var store = new InMemoryOrderStore(fakeTime);

        List<OrderSummary> aliceCreated = [];
        List<OrderSummary> bobCreated = [];

        for (int i = 0; i < 5; i++)
        {
            aliceCreated.Add(store.Create("alice", InMemoryCatalogStore.StarterPackId, $"Alice-{i}", 1, 10m));
            fakeTime.Advance(TimeSpan.FromSeconds(1));
        }

        for (int i = 0; i < 4; i++)
        {
            bobCreated.Add(store.Create("bob", InMemoryCatalogStore.ProLicenseId, $"Bob-{i}", 1, 20m));
            fakeTime.Advance(TimeSpan.FromSeconds(1));
        }

        return (store, aliceCreated, bobCreated);
    }

    [Fact]
    public void Should_ReturnEmptyPage_When_AdminCursorMatchesCustomersOldestOrder()
    {
        var (store, _, bob) = CreatePagedStore();
        OrderPage admin = store.ListForUser("admin", includeAll: true, limit: bob.Count);
        Assert.NotNull(admin.NextCursor);

        OrderPage last = store.ListForUser("bob", includeAll: false, limit: 2, cursor: admin.NextCursor);

        Assert.Empty(last.Items);
        Assert.Null(last.NextCursor);
    }

    [Fact]
    public void Should_KeepPartialLastPageStable_When_NewerOrderInserted()
    {
        var (store, aliceCreated, _) = CreatePagedStore();
        OrderPage alicePage1 = store.ListForUser("alice", includeAll: false, limit: 2);
        Assert.Equal(2, alicePage1.Items.Count);
        Assert.NotNull(alicePage1.NextCursor);

        // Concurrent newer order arrives between page 1 and page 2; cursor stays stable without duplicates.
        OrderSummary aliceNewest = store.Create("alice", InMemoryCatalogStore.StarterPackId, "Alice-Newest", 1, 10m);

        OrderPage alicePage2 = store.ListForUser("alice", includeAll: false, limit: 2, cursor: alicePage1.NextCursor);
        Assert.Equal(2, alicePage2.Items.Count);
        Assert.NotNull(alicePage2.NextCursor);

        OrderPage alicePage3 = store.ListForUser("alice", includeAll: false, limit: 2, cursor: alicePage2.NextCursor);
        Assert.Single(alicePage3.Items);
        Assert.Null(alicePage3.NextCursor);

        Guid[] collectedAlice = alicePage1.Items
            .Concat(alicePage2.Items)
            .Concat(alicePage3.Items)
            .Select(o => o.Id)
            .ToArray();
        Assert.Equal(aliceCreated.AsEnumerable().Reverse().Select(o => o.Id).ToArray(), collectedAlice);
        Assert.DoesNotContain(aliceNewest.Id, collectedAlice);
    }

    [Fact]
    public void Should_StopAtFullPage_When_OrderCountIsExactMultiple()
    {
        var (store, _, _) = CreatePagedStore();
        OrderPage bobPage1 = store.ListForUser("bob", includeAll: false, limit: 2);
        Assert.Equal(2, bobPage1.Items.Count);
        Assert.NotNull(bobPage1.NextCursor);

        OrderPage bobPage2 = store.ListForUser("bob", includeAll: false, limit: 2, cursor: bobPage1.NextCursor);
        Assert.Equal(2, bobPage2.Items.Count);
        Assert.Null(bobPage2.NextCursor);
    }

    [Fact]
    public void Should_ReturnNoCursor_When_CustomerIsUnknown()
    {
        var (store, _, _) = CreatePagedStore();
        OrderPage emptyPage = store.ListForUser("charlie", includeAll: false, limit: 10);
        Assert.Empty(emptyPage.Items);
        Assert.Null(emptyPage.NextCursor);
    }

    [Fact]
    public void Should_TraverseAllCustomersNewestFirst_When_AdminListsOrders()
    {
        var (store, alice, bob) = CreatePagedStore();
        List<Guid> allCollected = [];
        string? cursor = null;
        do
        {
            OrderPage page = store.ListForUser("admin", includeAll: true, limit: 3, cursor: cursor);
            allCollected.AddRange(page.Items.Select(o => o.Id));
            cursor = page.NextCursor;
        } while (cursor is not null);

        Assert.Equal(alice.Concat(bob).Reverse().Select(order => order.Id), allCollected);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(InMemoryOrderStore.MaxPageLimit + 1)]
    public void Should_ThrowArgumentOutOfRangeException_When_ListForUserInvalidLimit(int invalidLimit)
    {
        var store = new InMemoryOrderStore(TimeProvider.System);
        Assert.Throws<ArgumentOutOfRangeException>(() => store.ListForUser("alice", includeAll: false, limit: invalidLimit));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-valid-cursor")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAA")]
    public void Should_ThrowArgumentException_When_ListForUserInvalidCursor(string invalidCursor)
    {
        var store = new InMemoryOrderStore(TimeProvider.System);
        Assert.Throws<ArgumentException>(() => store.ListForUser("alice", includeAll: false, limit: 10, cursor: invalidCursor));
    }

    [Fact]
    public void Should_MaintainDescendingOrder_When_CreateWithOutOfOrderAndEqualTimestamps()
    {
        var baseTime = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var mutableTime = new MutableTimeProvider(baseTime.AddMinutes(10));
        var store = new InMemoryOrderStore(mutableTime);

        OrderSummary t10 = store.Create("alice", InMemoryCatalogStore.StarterPackId, "T+10", 1, 10m);

        mutableTime.UtcNow = baseTime.AddMinutes(20);
        OrderSummary t20 = store.Create("bob", InMemoryCatalogStore.ProLicenseId, "T+20", 1, 20m);

        // Out-of-order earlier timestamp
        mutableTime.UtcNow = baseTime.AddMinutes(5);
        OrderSummary t5 = store.Create("alice", InMemoryCatalogStore.StarterPackId, "T+5", 1, 10m);

        // Out-of-order middle timestamp with two orders at the exact same timestamp
        mutableTime.UtcNow = baseTime.AddMinutes(15);
        OrderSummary t15First = store.Create("alice", InMemoryCatalogStore.StarterPackId, "T+15-1", 1, 10m);
        OrderSummary t15Second = store.Create("alice", InMemoryCatalogStore.StarterPackId, "T+15-2", 1, 10m);

        IReadOnlyList<OrderSummary> aliceAll = store.ListForUser("alice", includeAll: false, limit: 10).Items;
        Assert.Equal([t15Second.Id, t15First.Id, t10.Id, t5.Id], aliceAll.Select(o => o.Id).ToArray());

        IReadOnlyList<OrderSummary> globalAll = store.ListForUser("admin", includeAll: true, limit: 10).Items;
        Assert.Equal([t20.Id, t15Second.Id, t15First.Id, t10.Id, t5.Id], globalAll.Select(o => o.Id).ToArray());

        // Cursor pagination across equal timestamps must not skip or duplicate either tied order
        List<Guid> pagedAlice = [];
        string? cursor = null;
        do
        {
            OrderPage page = store.ListForUser("alice", includeAll: false, limit: 1, cursor: cursor);
            Assert.Single(page.Items);
            pagedAlice.Add(page.Items[0].Id);
            cursor = page.NextCursor;
        } while (cursor is not null);

        Assert.Equal([t15Second.Id, t15First.Id, t10.Id, t5.Id], pagedAlice);
    }

    [Fact]
    public async Task Should_PreserveIsolationAndOrdering_When_ConcurrentCreateAndListForUser()
    {
        var store = new InMemoryOrderStore(TimeProvider.System);
        const int customerCount = 10;
        const int ordersPerCustomer = 50;

        Task[] writers = Enumerable.Range(0, customerCount)
            .Select(customerIndex => Task.Run(() =>
            {
                string customerId = $"customer-{customerIndex}";
                for (int i = 0; i < ordersPerCustomer; i++)
                {
                    OrderSummary created = store.Create(
                        customerId,
                        InMemoryCatalogStore.StarterPackId,
                        $"Item-{i}",
                        1,
                        10m);
                    Assert.NotNull(store.FindById(created.Id));
                }
            }))
            .ToArray();

        Task[] readers = Enumerable.Range(0, customerCount)
            .Select(customerIndex => Task.Run(() =>
            {
                string customerId = $"customer-{customerIndex}";
                for (int i = 0; i < 40; i++)
                {
                    OrderPage customerPage = store.ListForUser(customerId, includeAll: false, limit: 20);
                    Assert.All(customerPage.Items, o => Assert.Equal(customerId, o.CustomerSubjectId));
                    AssertDescending(customerPage.Items);

                    OrderPage adminPage = store.ListForUser("admin", includeAll: true, limit: 25);
                    AssertDescending(adminPage.Items);
                }
            }))
            .ToArray();

        await Task.WhenAll(writers.Concat(readers));

        List<OrderSummary> allOrders = ReadAllOrders(store, "admin", includeAll: true);
        Assert.Equal(customerCount * ordersPerCustomer, allOrders.Count);
        Assert.Distinct(allOrders.Select(order => order.Id));
        AssertDescending(allOrders);
        for (int customerIndex = 0; customerIndex < customerCount; customerIndex++)
        {
            string customerId = $"customer-{customerIndex}";
            List<OrderSummary> customerOrders = ReadAllOrders(store, customerId, includeAll: false);
            Assert.All(customerOrders, order => Assert.Equal(customerId, order.CustomerSubjectId));
            Assert.Distinct(customerOrders.Select(order => order.Id));
            Assert.Equal(ordersPerCustomer, customerOrders.Count);
            AssertDescending(customerOrders);
        }
    }

    [Fact]
    [Trait("Category", "Benchmark")]
    public async Task Should_DemonstrateConstantCustomerReadCost_When_BenchmarkingTenThousandOrdersAcrossOneHundredCustomers()
    {
        const int totalOrders = 10_000;
        const int customerCount = 100;
        const int pageLimit = InMemoryOrderStore.DefaultPageLimit;
        const int iterations = 200;

        var baselineTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero));
        var postFixTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero));
        var baselineStore = new BaselineFullScanOrderStore(baselineTime);
        var indexedStore = new InMemoryOrderStore(postFixTime);

        for (int i = 0; i < totalOrders; i++)
        {
            string customerId = $"customer-{i % customerCount}";
            baselineStore.Create(customerId, InMemoryCatalogStore.StarterPackId, "Starter", 1, 49.00m);
            indexedStore.Create(customerId, InMemoryCatalogStore.StarterPackId, "Starter", 1, 49.00m);
            baselineTime.Advance(TimeSpan.FromMilliseconds(10));
            postFixTime.Advance(TimeSpan.FromMilliseconds(10));
        }

        // Warm up JIT
        _ = baselineStore.ListForUser("customer-42", includeAll: false);
        _ = baselineStore.ListForUser("admin", includeAll: true);
        _ = indexedStore.ListForUser("customer-42", includeAll: false, limit: pageLimit);
        _ = indexedStore.ListForUser("admin", includeAll: true, limit: pageLimit);

        (TimeSpan baselineCustomerTime, long baselineCustomerBytes) = Measure(iterations, () =>
            _ = baselineStore.ListForUser("customer-42", includeAll: false));
        (TimeSpan postFixCustomerTime, long postFixCustomerBytes) = Measure(iterations, () =>
            _ = indexedStore.ListForUser("customer-42", includeAll: false, limit: pageLimit));

        (TimeSpan baselineAdminTime, long baselineAdminBytes) = Measure(iterations, () =>
            _ = baselineStore.ListForUser("admin", includeAll: true));
        (TimeSpan postFixAdminTime, long postFixAdminBytes) = Measure(iterations, () =>
            _ = indexedStore.ListForUser("admin", includeAll: true, limit: pageLimit));

        // Concurrent write + read benchmark
        using var cts = new CancellationTokenSource();
        Task baselineWriter = Task.Run(() =>
        {
            int i = 0;
            while (!cts.Token.IsCancellationRequested)
                baselineStore.Create($"writer-{i++ % 10}", InMemoryCatalogStore.StarterPackId, "Starter", 1, 49.00m);
        });
        (TimeSpan baselineConcurrentTime, long baselineConcurrentBytes) = Measure(50, () =>
            _ = baselineStore.ListForUser("customer-42", includeAll: false));
        cts.Cancel();
        await baselineWriter;

        using var cts2 = new CancellationTokenSource();
        Task indexedWriter = Task.Run(() =>
        {
            int i = 0;
            while (!cts2.Token.IsCancellationRequested)
                indexedStore.Create($"writer-{i++ % 10}", InMemoryCatalogStore.StarterPackId, "Starter", 1, 49.00m);
        });
        (TimeSpan postFixConcurrentTime, long postFixConcurrentBytes) = Measure(50, () =>
            _ = indexedStore.ListForUser("customer-42", includeAll: false, limit: pageLimit));
        cts2.Cancel();
        await indexedWriter;

        // Prove customer read cost stays constant as total store size grows 10x (1,000 vs 10,000 orders)
        var smallTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero));
        var smallStore = new InMemoryOrderStore(smallTime);
        for (int i = 0; i < 1_000; i++)
        {
            smallStore.Create($"customer-{i % 10}", InMemoryCatalogStore.StarterPackId, "Starter", 1, 49.00m);
            smallTime.Advance(TimeSpan.FromMilliseconds(10));
        }

        _ = smallStore.ListForUser("customer-5", includeAll: false, limit: pageLimit);
        (_, long smallStoreCustomerBytes) = Measure(iterations, () =>
            _ = smallStore.ListForUser("customer-5", includeAll: false, limit: pageLimit));
        (_, long largeStoreCustomerBytes) = Measure(iterations, () =>
            _ = indexedStore.ListForUser("customer-5", includeAll: false, limit: pageLimit));

        output.WriteLine($"Customer read ({iterations}x, 10k orders / 100 customers):");
        output.WriteLine($"  Baseline : {baselineCustomerTime.TotalMilliseconds:F2} ms, {baselineCustomerBytes:N0} bytes");
        output.WriteLine($"  Post-fix : {postFixCustomerTime.TotalMilliseconds:F2} ms, {postFixCustomerBytes:N0} bytes");
        output.WriteLine($"SysAdmin read ({iterations}x, 10k orders / 100 customers):");
        output.WriteLine($"  Baseline : {baselineAdminTime.TotalMilliseconds:F2} ms, {baselineAdminBytes:N0} bytes");
        output.WriteLine($"  Post-fix : {postFixAdminTime.TotalMilliseconds:F2} ms, {postFixAdminBytes:N0} bytes");
        output.WriteLine($"Customer read under concurrent writes (50x):");
        output.WriteLine($"  Baseline : {baselineConcurrentTime.TotalMilliseconds:F2} ms, {baselineConcurrentBytes:N0} bytes");
        output.WriteLine($"  Post-fix : {postFixConcurrentTime.TotalMilliseconds:F2} ms, {postFixConcurrentBytes:N0} bytes");
        output.WriteLine($"Customer read scaling (1k vs 10k total orders, {iterations}x):");
        output.WriteLine($"  1k orders  : {smallStoreCustomerBytes:N0} bytes");
        output.WriteLine($"  10k orders : {largeStoreCustomerBytes:N0} bytes");

        Assert.True(
            postFixCustomerBytes * 10 < baselineCustomerBytes,
            $"Expected post-fix customer allocations ({postFixCustomerBytes}) to be >10x lower than baseline ({baselineCustomerBytes}).");
        Assert.True(
            postFixAdminBytes * 10 < baselineAdminBytes,
            $"Expected post-fix SysAdmin allocations ({postFixAdminBytes}) to be >10x lower than baseline ({baselineAdminBytes}).");
        Assert.True(
            postFixConcurrentBytes * 10 < baselineConcurrentBytes,
            $"Expected post-fix concurrent allocations ({postFixConcurrentBytes}) to be >10x lower than baseline ({baselineConcurrentBytes}).");
        Assert.InRange(largeStoreCustomerBytes, 0, smallStoreCustomerBytes + iterations * 64L);
    }

    private static (TimeSpan Elapsed, long AllocatedBytes) Measure(int iterations, Action action)
    {
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
            action();
        sw.Stop();
        long bytesAfter = GC.GetAllocatedBytesForCurrentThread();
        return (sw.Elapsed, bytesAfter - bytesBefore);
    }

    private static List<OrderSummary> ReadAllOrders(InMemoryOrderStore store, string subjectId, bool includeAll)
    {
        List<OrderSummary> results = [];
        HashSet<string> cursors = [];
        string? cursor = null;
        do
        {
            OrderPage page = store.ListForUser(subjectId, includeAll, limit: 25, cursor: cursor);
            results.AddRange(page.Items);
            cursor = page.NextCursor;
            if (cursor is not null)
                Assert.True(cursors.Add(cursor), "Order cursor repeated.");
        } while (cursor is not null);

        return results;
    }

    private static void AssertDescending(IReadOnlyList<OrderSummary> orders)
    {
        for (int i = 1; i < orders.Count; i++)
            Assert.True(orders[i - 1].CreatedAtUtc >= orders[i].CreatedAtUtc);
    }

    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    /// <summary>
    ///     Replicates the pre-fix full-scan + sort implementation for side-by-side benchmarking.
    /// </summary>
    private sealed class BaselineFullScanOrderStore(TimeProvider timeProvider)
    {
        private readonly ConcurrentDictionary<Guid, OrderSummary> _orders = new();

        public IReadOnlyList<OrderSummary> ListForUser(string subjectId, bool includeAll)
        {
            IEnumerable<OrderSummary> query = includeAll
                ? _orders.Values
                : _orders.Values.Where(order => string.Equals(order.CustomerSubjectId, subjectId, StringComparison.Ordinal));

            return query.OrderByDescending(order => order.CreatedAtUtc).ToArray();
        }

        public OrderSummary Create(string subjectId, Guid catalogItemId, string itemName, int quantity, decimal unitPrice)
        {
            var order = new OrderSummary(
                Id: Guid.NewGuid(),
                CustomerSubjectId: subjectId,
                CatalogItemId: catalogItemId,
                ItemName: itemName,
                Quantity: quantity,
                UnitPrice: unitPrice,
                TotalPrice: unitPrice * quantity,
                CreatedAtUtc: timeProvider.GetUtcNow());

            _orders[order.Id] = order;
            return order;
        }
    }

    [Fact]
    public void Should_ReturnNull_When_FindByIdWithUnknownOrder()
    {
        var (store, _, _) = CreatePagedStore();
        Assert.Null(store.FindById(Guid.NewGuid()));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 1)]
    public void Should_BeRejected_When_CursorVersionOneInvalidPosition(long ticks, long sequence)
    {
        byte[] bytes = new byte[17];
        bytes[0] = 1;
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(1), ticks);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(9), sequence);
        string cursor = System.Buffers.Text.Base64Url.EncodeToString(bytes);
        var (store, _, _) = CreatePagedStore();
        Assert.Throws<ArgumentException>(() => store.ListForUser("alice", false, 2, cursor));
    }
}
