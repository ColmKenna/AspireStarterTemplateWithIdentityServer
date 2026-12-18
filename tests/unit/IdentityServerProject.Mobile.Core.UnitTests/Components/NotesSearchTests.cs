using System.Collections.Concurrent;
using Bunit;
using IdentityServerProject.Mobile.Core.Components.Pages;
using IdentityServerProject.Mobile.Core.Domain;
using IdentityServerProject.Mobile.Core.Services;
using IdentityServerProject.Mobile.Core.UnitTests.Infrastructure;

namespace IdentityServerProject.Mobile.Core.UnitTests.Components;

public sealed class NotesSearchTests : ClientComponentContext
{
    [Fact]
    public async Task Notes_RapidTypingBurst_DebouncesAndExecutesSingleSearchQuery()
    {
        await App.AddNoteAsync("Harbour ferry log", "Morning crossing details");
        await App.AddNoteAsync("Groceries", "Milk and bread");

        SpyNoteService spy = new(App.Notes);
        Services.AddSingleton<INoteService>(spy);

        IRenderedComponent<Notes> page = Render<Notes>();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".row").Count));

        spy.ClearCalls();

        string[] prefixes = ["h", "ha", "har", "harb", "harbo", "harbou", "harbour", "harbour ", "harbour f", "harbour fe"];
        foreach (string prefix in prefixes)
        {
            page.Find("input.search").Input(prefix);
        }

        // Before the debounce window elapses, no search query should have fired.
        Assert.Empty(spy.PageCalls);

        page.WaitForAssertion(
            () => Assert.Equal(["Harbour ferry log"], page.FindAll(".row-main strong").Select(e => e.TextContent)),
            TimeSpan.FromSeconds(2));

        // Exactly one paged SQLite query for the final debounced term.
        PageCall call = Assert.Single(spy.PageCalls);
        Assert.Equal("harbour fe", call.Term);
        Assert.Equal(0, call.Skip);
        Assert.Equal(Notes.InitialPageSize, call.Take);
        Assert.Empty(spy.LegacySearchCalls);
    }

    [Fact]
    public async Task Notes_SupersedingInFlightSearch_CancelsPreviousCancellationToken()
    {
        await App.AddNoteAsync("Harbour ferry", "Crossings");
        await App.AddNoteAsync("Groceries", "Apples");

        TaskCompletionSource firstQueryStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource firstQueryCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        SpyNoteService spy = new(App.Notes)
        {
            OnSearchPageAsync = async (term, skip, take, ct, inner) =>
            {
                if (term == "harbour")
                {
                    using CancellationTokenRegistration reg = ct.Register(() => firstQueryCancelled.TrySetResult());
                    firstQueryStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }

                return await inner(term, skip, take, ct);
            }
        };
        Services.AddSingleton<INoteService>(spy);

        IRenderedComponent<Notes> page = Render<Notes>();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".row").Count));

        page.Find("input.search").Input("harbour");
        await firstQueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // Typing a new query must cancel the superseded in-flight query's token.
        page.Find("input.search").Input("Groceries");
        await firstQueryCancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));

        page.WaitForAssertion(
            () => Assert.Equal(["Groceries"], page.FindAll(".row-main strong").Select(e => e.TextContent)),
            TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Notes_DisposingComponent_CancelsInFlightSearch()
    {
        await App.AddNoteAsync("Harbour ferry", "Crossings");

        TaskCompletionSource searchStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource searchCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        SpyNoteService spy = new(App.Notes)
        {
            OnSearchPageAsync = async (term, skip, take, ct, inner) =>
            {
                if (term == "harbour")
                {
                    using CancellationTokenRegistration reg = ct.Register(() => searchCancelled.TrySetResult());
                    searchStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }

                return await inner(term, skip, take, ct);
            }
        };
        Services.AddSingleton<INoteService>(spy);

        IRenderedComponent<Notes> page = Render<Notes>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".row")));

        page.Find("input.search").Input("harbour");
        await searchStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        page.Instance.Dispose();
        await searchCancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Notes_Virtualize_RendersBoundedPageForLargeNotebook()
    {
        for (int i = 1; i <= 120; i++)
        {
            App.Time.Advance(TimeSpan.FromSeconds(1));
            await App.AddNoteAsync($"Note {i:D3}", new string('x', 500));
        }

        SpyNoteService spy = new(App.Notes);
        Services.AddSingleton<INoteService>(spy);

        IRenderedComponent<Notes> page = Render<Notes>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".row")));

        int renderedRows = page.FindAll(".row").Count;
        Assert.InRange(renderedRows, 1, Notes.InitialPageSize);
        Assert.True(renderedRows < 120, $"Expected virtualized DOM to render fewer than 120 rows, but rendered {renderedRows}.");
        Assert.All(spy.PageCalls, c => Assert.True(c.Take <= Notes.InitialPageSize));
    }

    [Fact]
    public async Task Notes_LiveDataChange_RefreshesVirtualizedListWhilePreservingSearchTerm()
    {
        await App.AddNoteAsync("Harbour ferry", "Morning crossing");
        await App.AddNoteAsync("Groceries", "Milk");

        IRenderedComponent<Notes> page = Render<Notes>();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".row").Count));

        page.Find("input.search").Input("Harbour");
        page.WaitForAssertion(
            () => Assert.Equal(["Harbour ferry"], page.FindAll(".row-main strong").Select(e => e.TextContent)),
            TimeSpan.FromSeconds(2));

        App.Time.Advance(TimeSpan.FromMinutes(1));
        await App.AddNoteAsync("Harbour market", "Fresh fish");

        page.WaitForAssertion(
            () => Assert.Equal(["Harbour market", "Harbour ferry"], page.FindAll(".row-main strong").Select(e => e.TextContent)),
            TimeSpan.FromSeconds(2));
    }

    private sealed record PageCall(string? Term, int Skip, int Take);

    private sealed class SpyNoteService(INoteService inner) : INoteService
    {
        public ConcurrentQueue<PageCall> PageCalls { get; } = new();
        public ConcurrentQueue<string?> LegacySearchCalls { get; } = new();

        public Func<string?, int, int, CancellationToken, Func<string?, int, int, CancellationToken, Task<NoteSummaryPage>>, Task<NoteSummaryPage>>? OnSearchPageAsync { get; init; }

        public void ClearCalls()
        {
            while (PageCalls.TryDequeue(out _)) { }
            while (LegacySearchCalls.TryDequeue(out _)) { }
        }

        public Task<IReadOnlyList<Note>> SearchAsync(string? term, CancellationToken cancellationToken = default)
        {
            LegacySearchCalls.Enqueue(term);
            return inner.SearchAsync(term, cancellationToken);
        }

        public Task<NoteSummaryPage> SearchPageAsync(string? term, int skip, int take, CancellationToken cancellationToken = default)
        {
            PageCalls.Enqueue(new PageCall(term, skip, take));
            return OnSearchPageAsync is not null
                ? OnSearchPageAsync(term, skip, take, cancellationToken, inner.SearchPageAsync)
                : inner.SearchPageAsync(term, skip, take, cancellationToken);
        }

        public Task<NoteHomeSummary> GetHomeSummaryAsync(int recentCount = 5, CancellationToken cancellationToken = default) =>
            inner.GetHomeSummaryAsync(recentCount, cancellationToken);

        public Task<Note?> GetAsync(Guid id, CancellationToken cancellationToken = default) => inner.GetAsync(id, cancellationToken);
        public Task<Note> SaveAsync(Note note, CancellationToken cancellationToken = default) => inner.SaveAsync(note, cancellationToken);
        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => inner.DeleteAsync(id, cancellationToken);
    }
}
