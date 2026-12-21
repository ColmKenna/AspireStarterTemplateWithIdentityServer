using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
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
    public void Should_PaginateInAscendingSkuOrderWithoutDuplicatesOrOmissions_When_TraversingPages()
    {
        var store = new InMemoryCatalogStore();
        store.TryAdd("SKU-050", "Alpha", 10m);
        store.TryAdd("SKU-150", "Beta", 20m);
        store.TryAdd("SKU-250", "Gamma", 30m);
        store.TryAdd("SKU-350", "Delta", 40m);

        // Total 7 items: SKU-050, SKU-100, SKU-150, SKU-200, SKU-250, SKU-300, SKU-350
        List<string> collectedSkus = [];
        string? cursor = null;
        int pageCount = 0;

        do
        {
            CatalogPage page = store.List(limit: 3, cursor: cursor);
            Assert.InRange(page.Items.Count, 1, 3);
            collectedSkus.AddRange(page.Items.Select(item => item.Sku));
            cursor = page.NextCursor;
            pageCount++;
        } while (cursor is not null);

        Assert.Equal(3, pageCount);
        Assert.Equal(
            ["SKU-050", "SKU-100", "SKU-150", "SKU-200", "SKU-250", "SKU-300", "SKU-350"],
            collectedSkus);
    }

    [Fact]
    public void Should_OmitNextCursor_When_ItemCountIsExactMultipleOfLimit()
    {
        var store = new InMemoryCatalogStore();
        store.TryAdd("SKU-400", "Fourth", 40m);

        CatalogPage page1 = store.List(limit: 2);
        Assert.Equal(["SKU-100", "SKU-200"], page1.Items.Select(i => i.Sku).ToArray());
        Assert.NotNull(page1.NextCursor);

        CatalogPage page2 = store.List(limit: 2, cursor: page1.NextCursor);
        Assert.Equal(["SKU-300", "SKU-400"], page2.Items.Select(i => i.Sku).ToArray());
        Assert.Null(page2.NextCursor);
    }

    [Fact]
    public void Should_RemainConsistentWithoutDuplicatesOrOmissions_When_ItemsInsertedConcurrentlyDuringPagination()
    {
        var store = new InMemoryCatalogStore();
        store.TryAdd("SKU-400", "Fourth", 40m);
        store.TryAdd("SKU-500", "Fifth", 50m);

        // Page 1 returns SKU-100, SKU-200
        CatalogPage page1 = store.List(limit: 2);
        Assert.Equal(["SKU-100", "SKU-200"], page1.Items.Select(i => i.Sku).ToArray());
        Assert.NotNull(page1.NextCursor);

        // Concurrent insertions: one before cursor (SKU-050), one between pages (SKU-250), one at the tail (SKU-600)
        store.TryAdd("SKU-050", "Before Cursor", 5m);
        store.TryAdd("SKU-250", "Between Pages", 25m);
        store.TryAdd("SKU-600", "At Tail", 60m);

        List<string> remainingSkus = [];
        string? cursor = page1.NextCursor;
        do
        {
            CatalogPage page = store.List(limit: 2, cursor: cursor);
            remainingSkus.AddRange(page.Items.Select(i => i.Sku));
            cursor = page.NextCursor;
        } while (cursor is not null);

        // Must not duplicate SKU-100/SKU-200, must include SKU-250 and SKU-600 in strict ascending order
        Assert.Equal(["SKU-250", "SKU-300", "SKU-400", "SKU-500", "SKU-600"], remainingSkus);
    }

    [Fact]
    public async Task Should_PreserveAscendingOrderAndThreadSafety_When_ConcurrentWritesAndPagedReads()
    {
        var store = new InMemoryCatalogStore();
        const int writerCount = 4;
        const int itemsPerWriter = 50;

        Task[] writers = Enumerable.Range(0, writerCount)
            .Select(writerId => Task.Run(() =>
            {
                for (int i = 0; i < itemsPerWriter; i++)
                {
                    CatalogCreateResult result = store.TryAdd(
                        $"SKU-C{writerId:D2}-{i:D4}",
                        $"Concurrent Item {writerId}-{i}",
                        10m + i);
                    Assert.False(result.IsDuplicateSku);
                    Assert.NotNull(result.Item);
                }
            }))
            .ToArray();

        Task[] readers = Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() =>
            {
                for (int i = 0; i < 30; i++)
                {
                    CatalogPage page = store.List(limit: 25);
                    AssertAscendingSkus(page.Items);
                    if (page.NextCursor is not null)
                    {
                        CatalogPage nextPage = store.List(limit: 25, cursor: page.NextCursor);
                        AssertAscendingSkus(nextPage.Items);
                        if (nextPage.Items.Count > 0)
                        {
                            Assert.True(
                                StringComparer.OrdinalIgnoreCase.Compare(page.Items[^1].Sku, nextPage.Items[0].Sku) < 0);
                        }
                    }
                }
            }))
            .ToArray();

        await Task.WhenAll(writers.Concat(readers));

        List<string> allSkus = [];
        string? cursor = null;
        do
        {
            CatalogPage page = store.List(limit: 50, cursor: cursor);
            allSkus.AddRange(page.Items.Select(i => i.Sku));
            cursor = page.NextCursor;
        } while (cursor is not null);

        Assert.Equal(3 + writerCount * itemsPerWriter, allSkus.Count);
        Assert.Equal(allSkus.Count, allSkus.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        for (int i = 1; i < allSkus.Count; i++)
            Assert.True(StringComparer.OrdinalIgnoreCase.Compare(allSkus[i - 1], allSkus[i]) < 0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(InMemoryCatalogStore.MaxPageLimit + 1)]
    public void Should_ThrowArgumentOutOfRangeException_When_InvalidLimit(int invalidLimit)
    {
        var store = new InMemoryCatalogStore();
        Assert.Throws<ArgumentOutOfRangeException>(() => store.List(limit: invalidLimit));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-valid-cursor!")]
    [InlineData("AA")]
    public void Should_ThrowArgumentException_When_InvalidCursor(string invalidCursor)
    {
        var store = new InMemoryCatalogStore();
        Assert.Throws<ArgumentException>(() => store.List(limit: 10, cursor: invalidCursor));
    }

    [Fact]
    public void Should_RejectCursor_When_VersionIsUnsupportedOrPayloadIsInvalidUtf8OrWhitespace()
    {
        var store = new InMemoryCatalogStore();

        string wrongVersion = Base64Url.EncodeToString([2, (byte)'S', (byte)'K', (byte)'U']);
        string invalidUtf8 = Base64Url.EncodeToString([1, 0xFF, 0xFE]);
        string whitespaceSku = Base64Url.EncodeToString([1, (byte)' ', (byte)'\t']);

        Assert.Throws<ArgumentException>(() => store.List(limit: 10, cursor: wrongVersion));
        Assert.Throws<ArgumentException>(() => store.List(limit: 10, cursor: invalidUtf8));
        Assert.Throws<ArgumentException>(() => store.List(limit: 10, cursor: whitespaceSku));
    }

    [Fact]
    [Trait("Category", "Benchmark")]
    public void Should_DemonstrateBoundedPageReadCost_When_BenchmarkingOneThousandCatalogItems()
    {
        const int catalogSize = 1_000;
        const int pageLimit = InMemoryCatalogStore.DefaultPageLimit;
        const int iterations = 500;

        var baselineStore = new BaselineFullScanCatalogStore();
        var indexedStore = new InMemoryCatalogStore();

        for (int i = 0; i < catalogSize - 3; i++)
        {
            string sku = $"SKU-{i + 1000:D5}";
            string name = $"Catalog Product {i + 1000}";
            decimal price = 19.99m + (i % 100);
            baselineStore.TryAdd(sku, name, price);
            indexedStore.TryAdd(sku, name, price);
        }

        // Warm up JIT
        _ = baselineStore.List();
        CatalogPage warmFirstPage = indexedStore.List(limit: pageLimit);
        _ = indexedStore.List(limit: pageLimit, cursor: warmFirstPage.NextCursor);

        (TimeSpan baselineTime, long baselineBytes) = Measure(iterations, () => _ = baselineStore.List());
        (TimeSpan indexedFirstPageTime, long indexedFirstPageBytes) = Measure(iterations, () => _ = indexedStore.List(limit: pageLimit));
        (TimeSpan indexedNextPageTime, long indexedNextPageBytes) = Measure(iterations, () => _ = indexedStore.List(limit: pageLimit, cursor: warmFirstPage.NextCursor));

        // Verify scaling from 1,000 to 10,000 items keeps page allocations constant
        var largeStore = new InMemoryCatalogStore();
        for (int i = 0; i < 9_997; i++)
            largeStore.TryAdd($"SKU-{i + 1000:D5}", $"Catalog Product {i + 1000}", 19.99m + (i % 100));

        CatalogPage largeFirst = largeStore.List(limit: pageLimit);
        (TimeSpan largeNextPageTime, long largeNextPageBytes) = Measure(iterations, () => _ = largeStore.List(limit: pageLimit, cursor: largeFirst.NextCursor));

        output.WriteLine($"Catalog read ({iterations}x, {catalogSize:N0} items, pageLimit={pageLimit}):");
        output.WriteLine($"  Baseline full-scan : {baselineTime.TotalMilliseconds:F2} ms, {baselineBytes:N0} bytes");
        output.WriteLine($"  Indexed page 1     : {indexedFirstPageTime.TotalMilliseconds:F2} ms, {indexedFirstPageBytes:N0} bytes");
        output.WriteLine($"  Indexed page 2     : {indexedNextPageTime.TotalMilliseconds:F2} ms, {indexedNextPageBytes:N0} bytes");
        output.WriteLine($"  Indexed 10k page 2 : {largeNextPageTime.TotalMilliseconds:F2} ms, {largeNextPageBytes:N0} bytes");

        Assert.True(
            indexedFirstPageBytes * 10 < baselineBytes,
            $"Expected indexed page allocations ({indexedFirstPageBytes}) to be >10x lower than baseline ({baselineBytes}).");
        Assert.InRange(largeNextPageBytes, 0, indexedNextPageBytes + iterations * 64L);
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

    private static void AssertAscendingSkus(IReadOnlyList<CatalogItemSummary> items)
    {
        for (int i = 1; i < items.Count; i++)
            Assert.True(StringComparer.OrdinalIgnoreCase.Compare(items[i - 1].Sku, items[i].Sku) < 0);
    }

    /// <summary>
    ///     Replicates the pre-fix full-scan + sort implementation for side-by-side benchmarking.
    /// </summary>
    private sealed class BaselineFullScanCatalogStore
    {
        private readonly ConcurrentDictionary<Guid, CatalogItemSummary> _items = new();

        public BaselineFullScanCatalogStore()
        {
            _items.TryAdd(InMemoryCatalogStore.StarterPackId, new CatalogItemSummary(InMemoryCatalogStore.StarterPackId, "SKU-100", "Sales Starter Pack", 49.00m));
            _items.TryAdd(InMemoryCatalogStore.ProLicenseId, new CatalogItemSummary(InMemoryCatalogStore.ProLicenseId, "SKU-200", "Sales Pro Seat", 149.00m));
            _items.TryAdd(InMemoryCatalogStore.EnterpriseSupportId, new CatalogItemSummary(InMemoryCatalogStore.EnterpriseSupportId, "SKU-300", "Enterprise Support Add-On", 499.00m));
        }

        public void TryAdd(string sku, string name, decimal unitPrice)
        {
            var created = new CatalogItemSummary(Guid.NewGuid(), sku.Trim().ToUpperInvariant(), name.Trim(), unitPrice);
            _items[created.Id] = created;
        }

        public IReadOnlyList<CatalogItemSummary> List() =>
            _items.Values.OrderBy(item => item.Sku, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
