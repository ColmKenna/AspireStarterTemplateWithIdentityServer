using System.Collections.Concurrent;
using System.Diagnostics;
using Sales.Api.Features.Catalog;
using Xunit.Abstractions;

namespace Sales.Api.UnitTests;

public sealed class CatalogStoreTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Should_ContainStarterItemsAndLookupWorks_When_SeededCatalog()
    {
        var store = new InMemoryCatalogStore();

        IReadOnlyList<CatalogItemSummary> items = store.List();
        Assert.Equal(3, items.Count);

        CatalogItemSummary? found = await store.FindByIdAsync(InMemoryCatalogStore.StarterPackId);
        Assert.NotNull(found);
        Assert.Equal("SKU-100", found!.Sku);
    }

    [Fact]
    public void Should_NormalizeSkuAndRejectDuplicatesCaseInsensitively_When_TryAdd()
    {
        var store = new InMemoryCatalogStore();

        CatalogCreateResult created = store.TryAdd(" sku-900 ", " New Item ", 25.50m);
        Assert.False(created.IsDuplicateSku);
        Assert.Equal("SKU-900", created.Item!.Sku);
        Assert.Equal("New Item", created.Item.Name);

        CatalogCreateResult duplicate = store.TryAdd("SKU-900", "Another", 10m);
        Assert.True(duplicate.IsDuplicateSku);
        Assert.Null(duplicate.Item);
    }

    [Fact]
    public void Should_MaintainCaseInsensitiveSkuSortOrderAndImmutableSnapshot_When_AddingItemsOutOfOrder()
    {
        var store = new InMemoryCatalogStore();

        IReadOnlyList<CatalogItemSummary> initial1 = store.List();
        IReadOnlyList<CatalogItemSummary> initial2 = store.List();
        Assert.Same(initial1, initial2);
        Assert.Equal(["SKU-100", "SKU-200", "SKU-300"], initial1.Select(i => i.Sku).ToArray());

        Assert.False(store.TryAdd("sku-250", "Mid High", 250m).IsDuplicateSku);
        Assert.False(store.TryAdd("SKU-050", "First", 50m).IsDuplicateSku);
        Assert.False(store.TryAdd(" sku-150 ", "Mid Low", 150m).IsDuplicateSku);
        Assert.False(store.TryAdd("SKU-999", "Last", 999m).IsDuplicateSku);

        // Prior snapshot remains immutable
        Assert.Equal(["SKU-100", "SKU-200", "SKU-300"], initial1.Select(i => i.Sku).ToArray());

        IReadOnlyList<CatalogItemSummary> updated1 = store.List();
        IReadOnlyList<CatalogItemSummary> updated2 = store.List();
        Assert.Same(updated1, updated2);
        Assert.Equal(
            ["SKU-050", "SKU-100", "SKU-150", "SKU-200", "SKU-250", "SKU-300", "SKU-999"],
            updated1.Select(i => i.Sku).ToArray());

        // Returned read-only wrapper rejects mutation
        var mutableView = Assert.IsAssignableFrom<IList<CatalogItemSummary>>(updated1);
        Assert.Throws<NotSupportedException>(() => mutableView[0] = updated1[1]);
    }

    [Fact]
    public async Task Should_RejectDuplicateSkusAndKeepListConsistentWithFindById_When_ConcurrentAddsAndReads()
    {
        var store = new InMemoryCatalogStore();

        // Contended duplicate SKU race: exactly one thread must win
        const int contenderCount = 16;
        using var startGate = new ManualResetEventSlim(false);
        Task<CatalogCreateResult>[] duplicateTasks = Enumerable.Range(0, contenderCount)
            .Select(i => Task.Run(() =>
            {
                startGate.Wait();
                string sku = i % 2 == 0 ? "sku-race-001" : "  SKU-RACE-001  ";
                return store.TryAdd(sku, $"Race-{i}", 10m + i);
            }))
            .ToArray();

        startGate.Set();
        CatalogCreateResult[] duplicateResults = await Task.WhenAll(duplicateTasks);
        Assert.Single(duplicateResults, r => !r.IsDuplicateSku);
        Assert.Equal(contenderCount - 1, duplicateResults.Count(r => r.IsDuplicateSku && r.ConflictingSku == "SKU-RACE-001"));

        // Concurrent distinct writers + readers checking sort order and List -> FindByIdAsync consistency
        const int writerCount = 6;
        const int itemsPerWriter = 40;
        using var writersDone = new CancellationTokenSource();

        Task[] writers = Enumerable.Range(0, writerCount)
            .Select(w => Task.Run(() =>
            {
                for (int i = 0; i < itemsPerWriter; i++)
                {
                    int sequence = (itemsPerWriter - i) * 10 + w;
                    CatalogCreateResult result = store.TryAdd($"SKU-C{sequence:D4}", $"Item-{w}-{i}", 25m);
                    Assert.False(result.IsDuplicateSku);
                    Assert.NotNull(result.Item);
                }
            }))
            .ToArray();

        Task[] readers = Enumerable.Range(0, 4)
            .Select(_ => Task.Run(async () =>
            {
                while (!writersDone.Token.IsCancellationRequested)
                {
                    IReadOnlyList<CatalogItemSummary> snapshot = store.List();
                    AssertSortedBySku(snapshot);

                    foreach (CatalogItemSummary item in snapshot)
                    {
                        CatalogItemSummary? lookedUp = await store.FindByIdAsync(item.Id);
                        Assert.NotNull(lookedUp);
                        Assert.Equal(item, lookedUp);
                    }
                }
            }))
            .ToArray();

        await Task.WhenAll(writers);
        writersDone.Cancel();
        await Task.WhenAll(readers);

        IReadOnlyList<CatalogItemSummary> finalSnapshot = store.List();
        Assert.Equal(3 + 1 + writerCount * itemsPerWriter, finalSnapshot.Count);
        AssertSortedBySku(finalSnapshot);
    }

    [Fact]
    [Trait("Category", "Benchmark")]
    public void Should_DemonstrateZeroAllocationReadsAndFasterDuplicateChecks_When_BenchmarkingLargeCatalog()
    {
        const int largeItemCount = 2_000;
        const int smallItemCount = 200;
        const int listIterations = 500;
        const int duplicateIterations = 500;

        var baselineStore = new BaselineLinearScanCatalogStore();
        var optimizedStore = new InMemoryCatalogStore();
        var smallOptimizedStore = new InMemoryCatalogStore();

        for (int i = 0; i < largeItemCount; i++)
        {
            string sku = $"SKU-BENCH-{i:D5}";
            baselineStore.TryAdd(sku, $"Product {i}", 19.99m);
            optimizedStore.TryAdd(sku, $"Product {i}", 19.99m);
            if (i < smallItemCount)
                smallOptimizedStore.TryAdd(sku, $"Product {i}", 19.99m);
        }

        const string existingSku = "SKU-BENCH-00150";

        // Warm up JIT
        _ = baselineStore.List();
        _ = optimizedStore.List();
        _ = smallOptimizedStore.List();
        _ = baselineStore.TryAdd(existingSku, "Dup", 1m);
        _ = optimizedStore.TryAdd(existingSku, "Dup", 1m);
        _ = smallOptimizedStore.TryAdd(existingSku, "Dup", 1m);

        (TimeSpan baselineListTime, long baselineListBytes) = Measure(listIterations, () =>
            _ = baselineStore.List());
        (TimeSpan postFixListTime, long postFixListBytes) = Measure(listIterations, () =>
            _ = optimizedStore.List());
        (_, long smallListBytes) = Measure(listIterations, () =>
            _ = smallOptimizedStore.List());

        (TimeSpan baselineDupTime, long baselineDupBytes) = Measure(duplicateIterations, () =>
            _ = baselineStore.TryAdd(existingSku, "Dup", 1m));
        (TimeSpan postFixDupTime, long postFixDupBytes) = Measure(duplicateIterations, () =>
            _ = optimizedStore.TryAdd(existingSku, "Dup", 1m));
        (_, long smallDupBytes) = Measure(duplicateIterations, () =>
            _ = smallOptimizedStore.TryAdd(existingSku, "Dup", 1m));

        output.WriteLine($"Catalog List() ({listIterations}x, {largeItemCount} items):");
        output.WriteLine($"  Baseline : {baselineListTime.TotalMilliseconds:F2} ms, {baselineListBytes:N0} bytes");
        output.WriteLine($"  Post-fix : {postFixListTime.TotalMilliseconds:F2} ms, {postFixListBytes:N0} bytes");
        output.WriteLine($"  200 items: {smallListBytes:N0} bytes");
        output.WriteLine($"Duplicate TryAdd() ({duplicateIterations}x, {largeItemCount} items):");
        output.WriteLine($"  Baseline : {baselineDupTime.TotalMilliseconds:F2} ms, {baselineDupBytes:N0} bytes");
        output.WriteLine($"  Post-fix : {postFixDupTime.TotalMilliseconds:F2} ms, {postFixDupBytes:N0} bytes");
        output.WriteLine($"  200 items: {smallDupBytes:N0} bytes");

        Assert.Equal(0, postFixListBytes);
        Assert.Equal(0, smallListBytes);
        Assert.True(
            baselineListBytes > 0,
            $"Expected baseline List() to allocate memory, got {baselineListBytes} bytes.");
        Assert.True(
            postFixDupBytes * 10 < baselineDupBytes,
            $"Expected post-fix duplicate TryAdd allocations ({postFixDupBytes}) to be >10x lower than baseline ({baselineDupBytes}).");
        Assert.InRange(postFixDupBytes, 0, smallDupBytes + duplicateIterations * 64L);
    }

    private static (TimeSpan Elapsed, long AllocatedBytes) Measure(int iterations, Action action)
    {
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        long startTimestamp = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++)
            action();
        TimeSpan elapsed = Stopwatch.GetElapsedTime(startTimestamp);
        long bytesAfter = GC.GetAllocatedBytesForCurrentThread();
        return (elapsed, bytesAfter - bytesBefore);
    }

    private static void AssertSortedBySku(IReadOnlyList<CatalogItemSummary> items)
    {
        for (int i = 1; i < items.Count; i++)
        {
            Assert.True(
                StringComparer.OrdinalIgnoreCase.Compare(items[i - 1].Sku, items[i].Sku) < 0,
                $"Expected '{items[i - 1].Sku}' to precede '{items[i].Sku}'.");
        }
    }

    /// <summary>
    ///     Replicates the pre-fix full-sort read and O(N) duplicate SKU scan for side-by-side benchmarking.
    /// </summary>
    private sealed class BaselineLinearScanCatalogStore
    {
        private readonly ConcurrentDictionary<Guid, CatalogItemSummary> _items = new();
        private readonly Lock _skuGate = new();

        public IReadOnlyList<CatalogItemSummary> List() =>
            _items.Values.OrderBy(item => item.Sku, StringComparer.OrdinalIgnoreCase).ToArray();

        public CatalogCreateResult TryAdd(string sku, string name, decimal unitPrice)
        {
            string normalizedSku = sku.Trim().ToUpperInvariant();
            string normalizedName = name.Trim();

            lock (_skuGate)
            {
                if (_items.Values.Any(existing =>
                        string.Equals(existing.Sku, normalizedSku, StringComparison.OrdinalIgnoreCase)))
                    return CatalogCreateResult.DuplicateSku(normalizedSku);

                var created = new CatalogItemSummary(Guid.NewGuid(), normalizedSku, normalizedName, unitPrice);
                _items[created.Id] = created;
                return CatalogCreateResult.Created(created);
            }
        }
    }
}
