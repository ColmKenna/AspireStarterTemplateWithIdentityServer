using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Sales.Api.Features.Catalog;
using Xunit.Abstractions;

namespace Sales.Api.UnitTests;

public sealed class CatalogPaginationTests(ITestOutputHelper output)
{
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

    [Fact]
    public async Task Should_KeepPaginatedReadsSortedNonStallingAndResolvableById_When_ConcurrentWritesRun()
    {
        var store = new InMemoryCatalogStore();
        const int initialItems = 150;
        for (int i = 0; i < initialItems; i++)
            Assert.False(store.TryAdd($"SKU-INIT-{i:D4}", $"Initial {i}", 10m + i).IsDuplicateSku);

        const int writerCount = 4;
        const int itemsPerWriter = 100;
        const int readerCount = 4;
        using var startGate = new ManualResetEventSlim(false);
        using var writersDone = new CancellationTokenSource();
        long totalPagesRead = 0;

        Task[] writers = Enumerable.Range(0, writerCount)
            .Select(writerId => Task.Run(() =>
            {
                startGate.Wait();
                for (int i = 0; i < itemsPerWriter; i++)
                {
                    int sequence = (itemsPerWriter - i) * 10 + writerId;
                    CatalogCreateResult result = store.TryAdd(
                        $"SKU-LIVE-{sequence:D5}",
                        $"Live Item {writerId}-{i}",
                        25m + i);
                    Assert.False(result.IsDuplicateSku);
                    Assert.NotNull(result.Item);
                }
            }))
            .ToArray();

        Task[] readers = Enumerable.Range(0, readerCount)
            .Select(_ => Task.Run(async () =>
            {
                startGate.Wait();
                int iterations = 0;
                while (!writersDone.Token.IsCancellationRequested || iterations < 10)
                {
                    string? cursor = null;
                    string? previousLastSku = null;
                    for (int pageIndex = 0; pageIndex < 4; pageIndex++)
                    {
                        CatalogPage page = store.List(limit: 25, cursor: cursor);
                        AssertAscendingSkus(page.Items);
                        if (previousLastSku is not null && page.Items.Count > 0)
                        {
                            Assert.True(
                                StringComparer.OrdinalIgnoreCase.Compare(previousLastSku, page.Items[0].Sku) < 0,
                                $"Expected cursor boundary '{previousLastSku}' to precede '{page.Items[0].Sku}'.");
                        }

                        foreach (CatalogItemSummary item in page.Items)
                        {
                            CatalogItemSummary? resolved = await store.FindByIdAsync(item.Id);
                            Assert.NotNull(resolved);
                            Assert.Equal(item, resolved);
                        }

                        Interlocked.Increment(ref totalPagesRead);
                        if (page.NextCursor is null)
                            break;

                        previousLastSku = page.Items[^1].Sku;
                        cursor = page.NextCursor;
                    }

                    iterations++;
                }
            }))
            .ToArray();

        startGate.Set();
        await Task.WhenAll(writers).WaitAsync(TimeSpan.FromSeconds(15));
        writersDone.Cancel();
        await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(15));

        Assert.True(Volatile.Read(ref totalPagesRead) >= readerCount * 10);

        List<string> finalSkus = [];
        string? sweepCursor = null;
        do
        {
            CatalogPage page = store.List(limit: InMemoryCatalogStore.MaxPageLimit, cursor: sweepCursor);
            finalSkus.AddRange(page.Items.Select(item => item.Sku));
            sweepCursor = page.NextCursor;
        } while (sweepCursor is not null);

        Assert.Equal(3 + initialItems + writerCount * itemsPerWriter, finalSkus.Count);
        Assert.Equal(finalSkus.Count, finalSkus.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        for (int i = 1; i < finalSkus.Count; i++)
            Assert.True(StringComparer.OrdinalIgnoreCase.Compare(finalSkus[i - 1], finalSkus[i]) < 0);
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

    [Fact]
    [Trait("Category", "Benchmark")]
    public void Should_IncreaseConcurrentPaginatedReadThroughput_When_LockFreeReadersRunWithConcurrentWriters()
    {
        const int initialCatalogSize = 2_000;
        const int pageLimit = InMemoryCatalogStore.MaxPageLimit;
        int readerCount = Math.Clamp(Environment.ProcessorCount, 2, 4);
        TimeSpan duration = TimeSpan.FromMilliseconds(200);

        var lockedStore = new BaselineLockedCatalogStore();
        var lockFreeStore = new InMemoryCatalogStore();

        for (int i = 0; i < initialCatalogSize - 3; i++)
        {
            string sku = $"SKU-{i + 1000:D5}";
            string name = $"Catalog Product {i + 1000}";
            decimal price = 19.99m + (i % 100);
            lockedStore.TryAdd(sku, name, price);
            lockFreeStore.TryAdd(sku, name, price);
        }

        // Warm up JIT
        CatalogPage lockedWarm = lockedStore.List(limit: pageLimit);
        _ = lockedStore.List(limit: pageLimit, cursor: lockedWarm.NextCursor);
        CatalogPage lockFreeWarm = lockFreeStore.List(limit: pageLimit);
        _ = lockFreeStore.List(limit: pageLimit, cursor: lockFreeWarm.NextCursor);

        (long lockedReads, long lockedWrites, TimeSpan lockedElapsed) = MeasureConcurrentThroughput(
            readerCount,
            duration,
            cursor => lockedStore.List(limit: pageLimit, cursor: cursor),
            seq => lockedStore.TryAdd($"SKU-W-{seq:D6}", $"Write {seq}", 29.99m));

        (long lockFreeReads, long lockFreeWrites, TimeSpan lockFreeElapsed) = MeasureConcurrentThroughput(
            readerCount,
            duration,
            cursor => lockFreeStore.List(limit: pageLimit, cursor: cursor),
            seq => lockFreeStore.TryAdd($"SKU-W-{seq:D6}", $"Write {seq}", 29.99m));

        double lockedReadsPerSec = lockedReads / lockedElapsed.TotalSeconds;
        double lockFreeReadsPerSec = lockFreeReads / lockFreeElapsed.TotalSeconds;
        double speedup = lockedReadsPerSec > 0 ? lockFreeReadsPerSec / lockedReadsPerSec : double.PositiveInfinity;

        output.WriteLine($"Concurrent paginated reads ({readerCount} readers + 1 writer, {initialCatalogSize:N0} initial items, pageLimit={pageLimit}):");
        output.WriteLine($"  Locked baseline : {lockedReads:N0} reads ({lockedReadsPerSec:N0} reads/s), {lockedWrites:N0} writes in {lockedElapsed.TotalMilliseconds:F1} ms");
        output.WriteLine($"  Lock-free store : {lockFreeReads:N0} reads ({lockFreeReadsPerSec:N0} reads/s), {lockFreeWrites:N0} writes in {lockFreeElapsed.TotalMilliseconds:F1} ms");
        output.WriteLine($"  Speedup         : {speedup:F2}x");

        Assert.True(lockFreeReads > 0, "Expected lock-free store to complete reads.");
        Assert.True(lockFreeWrites > 0, "Expected lock-free store to complete concurrent writes.");
        Assert.True(
            lockFreeReadsPerSec > lockedReadsPerSec,
            $"Expected lock-free throughput ({lockFreeReadsPerSec:N0} reads/s) to exceed locked baseline ({lockedReadsPerSec:N0} reads/s).");
    }

    private static (long TotalReads, long TotalWrites, TimeSpan Elapsed) MeasureConcurrentThroughput(
        int readerCount,
        TimeSpan duration,
        Func<string?, CatalogPage> readPage,
        Action<int> writeItem)
    {
        using var ready = new CountdownEvent(readerCount + 1);
        using var startGate = new ManualResetEventSlim(false);
        int stop = 0;
        long totalReads = 0;
        long totalWrites = 0;

        Thread[] workers = new Thread[readerCount + 1];
        for (int r = 0; r < readerCount; r++)
        {
            workers[r] = new Thread(() =>
            {
                ready.Signal();
                startGate.Wait();
                long localReads = 0;
                while (Volatile.Read(ref stop) == 0)
                {
                    CatalogPage firstPage = readPage(null);
                    localReads++;
                    if (firstPage.NextCursor is not null)
                    {
                        _ = readPage(firstPage.NextCursor);
                        localReads++;
                    }
                }

                Interlocked.Add(ref totalReads, localReads);
            }) { IsBackground = true };
        }

        workers[readerCount] = new Thread(() =>
        {
            ready.Signal();
            startGate.Wait();
            int seq = 0;
            while (Volatile.Read(ref stop) == 0)
            {
                writeItem(seq++);
                Interlocked.Increment(ref totalWrites);
            }
        }) { IsBackground = true };

        foreach (Thread worker in workers)
            worker.Start();

        ready.Wait();
        long startTimestamp = Stopwatch.GetTimestamp();
        startGate.Set();
        Thread.Sleep(duration);
        Volatile.Write(ref stop, 1);
        foreach (Thread worker in workers)
            worker.Join();
        TimeSpan elapsed = Stopwatch.GetElapsedTime(startTimestamp);

        return (Volatile.Read(ref totalReads), Volatile.Read(ref totalWrites), elapsed);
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

    /// <summary>
    ///     Replicates the pre-fix locked paginated read implementation for concurrent throughput benchmarking.
    /// </summary>
    private sealed class BaselineLockedCatalogStore
    {
        private readonly ConcurrentDictionary<Guid, CatalogItemSummary> _items = new();
        private readonly Lock _skuGate = new();
        private readonly HashSet<string> _skus = new(StringComparer.OrdinalIgnoreCase);
        private CatalogItemSummary[] _sortedItems = [];

        public BaselineLockedCatalogStore()
        {
            CatalogItemSummary[] seed =
            [
                new CatalogItemSummary(InMemoryCatalogStore.StarterPackId, "SKU-100", "Sales Starter Pack", 49.00m),
                new CatalogItemSummary(InMemoryCatalogStore.ProLicenseId, "SKU-200", "Sales Pro Seat", 149.00m),
                new CatalogItemSummary(InMemoryCatalogStore.EnterpriseSupportId, "SKU-300", "Enterprise Support Add-On", 499.00m),
            ];
            foreach (CatalogItemSummary item in seed)
            {
                _items.TryAdd(item.Id, item);
                _skus.Add(item.Sku);
            }
            Array.Sort(seed, static (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Sku, right.Sku));
            _sortedItems = seed;
        }

        public CatalogPage List(int? limit, string? cursor = null)
        {
            int effectiveLimit = limit ?? InMemoryCatalogStore.DefaultPageLimit;
            InMemoryCatalogStore.CatalogCursor? parsedCursor = null;
            if (cursor is not null)
            {
                if (!InMemoryCatalogStore.TryParseCursor(cursor, out InMemoryCatalogStore.CatalogCursor decoded))
                    throw new ArgumentException("Cursor is invalid.", nameof(cursor));

                parsedCursor = decoded;
            }

            lock (_skuGate)
            {
                int startIndex = parsedCursor.HasValue
                    ? FindInsertIndex(_sortedItems, parsedCursor.Value.Sku)
                    : 0;

                if (startIndex >= _sortedItems.Length)
                    return new CatalogPage([], null);

                int take = Math.Min(effectiveLimit, _sortedItems.Length - startIndex);
                var items = new CatalogItemSummary[take];
                for (int i = 0; i < take; i++)
                    items[i] = _sortedItems[startIndex + i];

                int lastReturnedIndex = startIndex + take - 1;
                string? nextCursor = lastReturnedIndex < _sortedItems.Length - 1
                    ? EncodeCursor(_sortedItems[lastReturnedIndex].Sku)
                    : null;

                return new CatalogPage(items, nextCursor);
            }
        }

        public void TryAdd(string sku, string name, decimal unitPrice)
        {
            string normalizedSku = sku.Trim().ToUpperInvariant();
            string normalizedName = name.Trim();

            lock (_skuGate)
            {
                if (_skus.Contains(normalizedSku))
                    return;

                var created = new CatalogItemSummary(Guid.NewGuid(), normalizedSku, normalizedName, unitPrice);
                CatalogItemSummary[] currentItems = _sortedItems;
                int insertIndex = FindInsertIndex(currentItems, normalizedSku);
                var nextItems = new CatalogItemSummary[currentItems.Length + 1];
                if (insertIndex > 0)
                    Array.Copy(currentItems, 0, nextItems, 0, insertIndex);

                nextItems[insertIndex] = created;
                if (insertIndex < currentItems.Length)
                    Array.Copy(currentItems, insertIndex, nextItems, insertIndex + 1, currentItems.Length - insertIndex);

                _items[created.Id] = created;
                _skus.Add(normalizedSku);
                _sortedItems = nextItems;
            }
        }

        private static int FindInsertIndex(CatalogItemSummary[] items, string sku)
        {
            int low = 0;
            int high = items.Length;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (StringComparer.OrdinalIgnoreCase.Compare(items[mid].Sku, sku) <= 0)
                    low = mid + 1;
                else
                    high = mid;
            }

            return low;
        }

        private static string EncodeCursor(string sku)
        {
            byte[] payload = new byte[1 + Encoding.UTF8.GetByteCount(sku)];
            payload[0] = 1;
            Encoding.UTF8.GetBytes(sku.AsSpan(), payload.AsSpan(1));
            return Base64Url.EncodeToString(payload);
        }
    }
}
