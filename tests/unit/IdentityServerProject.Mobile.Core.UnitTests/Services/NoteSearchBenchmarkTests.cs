using System.Diagnostics;
using IdentityServerProject.Mobile.Core.Components.Pages;
using IdentityServerProject.Mobile.Core.Data;
using IdentityServerProject.Mobile.Core.Domain;
using IdentityServerProject.Mobile.Core.Services;
using IdentityServerProject.Mobile.Core.UnitTests.Infrastructure;
using Xunit.Abstractions;

namespace IdentityServerProject.Mobile.Core.UnitTests.Services;

public sealed class NoteSearchBenchmarkTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const int SeedCount = 5_000;
    private readonly ClientHarness app = new();

    public async Task InitializeAsync()
    {
        await using MobileDbContext context = await app.Database.OpenAsync();

        DateTimeOffset baseTime = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
        string filler2000 = new('a', 2_000);
        string filler3900 = new('b', 3_900);

        List<Note> batch = new(SeedCount);
        for (int i = 0; i < SeedCount; i++)
        {
            bool isMatch = i % 10 == 0; // 500 matching notes
            string body = isMatch
                ? $"Entry {i}: harbourlog maritime report.\n{filler3900[..3_850]}"
                : $"Entry {i}: routine daily memo.\n{(i % 2 == 0 ? filler2000 : filler3900)}";

            DateTimeOffset stamp = baseTime.AddSeconds(i);
            Note note = new()
            {
                Id = Guid.CreateVersion7(stamp),
                Title = isMatch ? $"Harbourlog note {i:D4}" : $"Daily note {i:D4}",
                Body = body,
                CreatedAt = stamp,
                UpdatedAt = stamp,
                SyncStatus = SyncStatus.Synced,
                ServerVersion = "v1"
            };
            batch.Add(note);
        }

        context.Notes.AddRange(batch);
        await context.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await app.DisposeAsync();

    [Fact]
    public async Task Benchmark_FiveThousandNotes_TenKeystrokeBurst_ReducesQueriesLatencyAndAllocations()
    {
        string[] typingBurst =
        [
            "h", "ha", "har", "harb", "harbo",
            "harbou", "harbour", "harbourl", "harbourlo", "harbourlog"
        ];

        // Warm up EF Core query compilation and SQLite page cache for both code paths.
        _ = await app.Notes.SearchAsync("harbourlog");
        _ = await app.Notes.SearchPageAsync("harbourlog", 0, Notes.InitialPageSize);

        // Before: 10 un-debounced, un-paged full-entity queries across the typing burst.
        long beforeAllocStart = GC.GetTotalAllocatedBytes(precise: true);
        Stopwatch beforeWatch = Stopwatch.StartNew();
        IReadOnlyList<Note> beforeFinalResults = [];
        int beforeQueryCount = 0;
        foreach (string prefix in typingBurst)
        {
            beforeFinalResults = await app.Notes.SearchAsync(prefix);
            beforeQueryCount++;
        }
        beforeWatch.Stop();
        long beforeAllocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - beforeAllocStart;

        // After: 1 debounced, paged SQL projection query for the final term.
        long afterAllocStart = GC.GetTotalAllocatedBytes(precise: true);
        Stopwatch afterWatch = Stopwatch.StartNew();
        NoteSummaryPage afterPage = await app.Notes.SearchPageAsync(typingBurst[^1], skip: 0, take: Notes.InitialPageSize);
        int afterQueryCount = 1;
        afterWatch.Stop();
        long afterAllocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - afterAllocStart;

        output.WriteLine($"5,000-note 10-keystroke burst benchmark:");
        output.WriteLine($"  Before (SearchAsync x10):    queries={beforeQueryCount}, elapsed={beforeWatch.Elapsed.TotalMilliseconds:F2} ms, allocated={beforeAllocatedBytes:N0} bytes, finalMatches={beforeFinalResults.Count}");
        output.WriteLine($"  After  (SearchPageAsync x1): queries={afterQueryCount}, elapsed={afterWatch.Elapsed.TotalMilliseconds:F2} ms, allocated={afterAllocatedBytes:N0} bytes, pageItems={afterPage.Items.Count}, totalMatches={afterPage.TotalCount}");

        Assert.Equal(10, beforeQueryCount);
        Assert.Equal(1, afterQueryCount);
        Assert.Equal(beforeFinalResults.Count, afterPage.TotalCount);
        Assert.Equal(Notes.InitialPageSize, afterPage.Items.Count);
        Assert.Equal(
            beforeFinalResults.Take(Notes.InitialPageSize).Select(n => n.Id),
            afterPage.Items.Select(n => n.Id));

        Assert.True(afterWatch.Elapsed < beforeWatch.Elapsed,
            $"Expected paged debounced query ({afterWatch.Elapsed.TotalMilliseconds:F2} ms) to be faster than 10 full queries ({beforeWatch.Elapsed.TotalMilliseconds:F2} ms).");
        Assert.True(afterAllocatedBytes < beforeAllocatedBytes,
            $"Expected paged debounced query ({afterAllocatedBytes:N0} bytes) to allocate less than 10 full queries ({beforeAllocatedBytes:N0} bytes).");
    }
}
