using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using IdentityServerProject.Mobile.Core;
using IdentityServerProject.Mobile.Core.Components;
using IdentityServerProject.Mobile.Core.Data;
using IdentityServerProject.Mobile.Core.Domain;
using IdentityServerProject.Mobile.Core.Services;
using IdentityServerProject.Mobile.Core.UnitTests.Infrastructure;

namespace IdentityServerProject.Mobile.Core.UnitTests.Services;

public sealed class NoteServiceTests : IAsyncLifetime
{
    private readonly ClientHarness app = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await app.DisposeAsync();

    [Fact]
    public async Task Save_NewNote_GetsAnIdAndIsQueuedForSync()
    {
        Note saved = await app.Notes.SaveAsync(new Note { Title = "Shopping list" });

        Assert.NotEqual(Guid.Empty, saved.Id);
        Assert.Equal(SyncStatus.Pending, saved.SyncStatus);
        Assert.Null(saved.ServerVersion);
        Assert.Equal(app.Time.GetUtcNow(), saved.CreatedAt);
        Assert.Equal("Shopping list", (await app.Notes.GetAsync(saved.Id))!.Title);
    }

    [Fact]
    public async Task Save_TrimsTextAndStoresABlankBodyAsNull()
    {
        Note saved = await app.Notes.SaveAsync(new Note { Title = "  Shopping list  ", Body = "   " });

        Assert.Equal("Shopping list", saved.Title);
        Assert.Null(saved.Body);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Save_WithoutATitle_IsRefused(string title)
    {
        await Assert.ThrowsAsync<ValidationException>(() => app.Notes.SaveAsync(new Note { Title = title }));

        Assert.Empty(await app.Notes.SearchAsync(null));
    }

    [Fact]
    public async Task Save_ATitleThatIsTooLong_IsRefused()
    {
        await Assert.ThrowsAsync<ValidationException>(() => app.Notes.SaveAsync(new Note { Title = new string('x', 201) }));
    }

    [Fact]
    public async Task Save_Existing_UpdatesTheRecordAndRequeuesIt()
    {
        Note created = await app.AddNoteAsync("Shopping list");
        await app.MarkEverythingSyncedAsync("v1");
        app.Time.Advance(TimeSpan.FromMinutes(5));

        Note edit = (await app.Notes.GetAsync(created.Id))!;
        edit.Title = "Weekly shop";
        await app.Notes.SaveAsync(edit);

        Note stored = (await app.Notes.GetAsync(created.Id))!;
        Assert.Equal("Weekly shop", stored.Title);
        Assert.Equal(SyncStatus.Pending, stored.SyncStatus);
        Assert.Equal("v1", stored.ServerVersion);
        Assert.Equal(created.CreatedAt, stored.CreatedAt);
        Assert.Equal(app.Time.GetUtcNow(), stored.UpdatedAt);
    }

    [Fact]
    public async Task Save_AnEditClearsTheServersPreviousRefusal()
    {
        Note created = await app.AddNoteAsync();
        await using (MobileDbContext context = await app.Database.OpenAsync())
        {
            (await context.Notes.SingleAsync()).SyncError = "Title already exists";
            await context.SaveChangesAsync();
        }

        Note edit = (await app.Notes.GetAsync(created.Id))!;
        edit.Title = "Different title";
        await app.Notes.SaveAsync(edit);

        Assert.Null((await app.Notes.GetAsync(created.Id))!.SyncError);
    }

    [Fact]
    public async Task Save_OfANoteThatNoLongerExists_IsRefused()
    {
        await Assert.ThrowsAsync<ValidationException>(() =>
            app.Notes.SaveAsync(new Note { Id = Guid.NewGuid(), Title = "Ghost" }));
    }

    [Fact]
    public async Task Search_MatchesTitleAndBody_IgnoringCase_MostRecentlyEditedFirst()
    {
        await app.AddNoteAsync("Harbour trip", "Bring a coat");
        app.Time.Advance(TimeSpan.FromMinutes(1));
        await app.AddNoteAsync("Packing", "Tickets for the HARBOUR ferry");
        app.Time.Advance(TimeSpan.FromMinutes(1));
        await app.AddNoteAsync("Unrelated");

        Assert.Equal(["Unrelated", "Packing", "Harbour trip"], (await app.Notes.SearchAsync(null)).Select(n => n.Title));
        Assert.Equal(["Packing", "Harbour trip"], (await app.Notes.SearchAsync("harbour")).Select(n => n.Title));
    }

    [Fact]
    public async Task Search_TreatsPercentAndUnderscoreLiterally()
    {
        await app.AddNoteAsync("100% done");
        await app.AddNoteAsync("Plain title");

        Assert.Equal(["100% done"], (await app.Notes.SearchAsync("%")).Select(n => n.Title));
        Assert.Empty(await app.Notes.SearchAsync("_"));
    }

    [Fact]
    public async Task SearchPage_RespectsSkipAndTakeBounds_ReturnsTotalCount_AndOrdersMostRecentFirst()
    {
        for (int i = 1; i <= 10; i++)
        {
            app.Time.Advance(TimeSpan.FromMinutes(1));
            await app.AddNoteAsync($"Note {i:D2}", $"Body {i:D2}");
        }

        NoteSummaryPage page1 = await app.Notes.SearchPageAsync(null, skip: 0, take: 3);
        NoteSummaryPage page2 = await app.Notes.SearchPageAsync(null, skip: 3, take: 4);
        NoteSummaryPage page3 = await app.Notes.SearchPageAsync(null, skip: 9, take: 5);

        Assert.Equal(10, page1.TotalCount);
        Assert.Equal(["Note 10", "Note 09", "Note 08"], page1.Items.Select(n => n.Title));

        Assert.Equal(10, page2.TotalCount);
        Assert.Equal(["Note 07", "Note 06", "Note 05", "Note 04"], page2.Items.Select(n => n.Title));

        Assert.Equal(10, page3.TotalCount);
        Assert.Equal(["Note 01"], page3.Items.Select(n => n.Title));
    }

    [Fact]
    public async Task SearchPage_MatchesTitleAndBody_IgnoringCase_AndTreatsWildcardsLiterally()
    {
        await app.AddNoteAsync("Harbour 100%", "Bring a coat");
        app.Time.Advance(TimeSpan.FromMinutes(1));
        await app.AddNoteAsync("Packing", "Tickets for the HARBOUR_ferry");
        app.Time.Advance(TimeSpan.FromMinutes(1));
        await app.AddNoteAsync("Unrelated", "Nothing matching here");

        NoteSummaryPage harbour = await app.Notes.SearchPageAsync("harbour", skip: 0, take: 10);
        NoteSummaryPage percent = await app.Notes.SearchPageAsync("%", skip: 0, take: 10);
        NoteSummaryPage underscore = await app.Notes.SearchPageAsync("_", skip: 0, take: 10);

        Assert.Equal(2, harbour.TotalCount);
        Assert.Equal(["Packing", "Harbour 100%"], harbour.Items.Select(n => n.Title));

        Assert.Equal(1, percent.TotalCount);
        Assert.Equal(["Harbour 100%"], percent.Items.Select(n => n.Title));

        Assert.Equal(1, underscore.TotalCount);
        Assert.Equal(["Packing"], underscore.Items.Select(n => n.Title));
    }

    [Fact]
    public async Task SearchPage_ProjectsBoundedBodyPreview_MatchingFormatExcerptForAllBodyShapes()
    {
        string singleLineShort = "Short single-line note";
        string singleLineExact80 = new('a', 80);
        string multiLine = "First line of multi-line note\r\n" + new string('m', 3500);
        string long4000 = string.Concat(Enumerable.Repeat("word ", 800)); // 4,000 chars

        (string Title, string? Body)[] cases =
        [
            ("Null body", null),
            ("Single line short", singleLineShort),
            ("Single line 80", singleLineExact80),
            ("Multi line", multiLine),
            ("Long 4000", long4000)
        ];

        Dictionary<Guid, Note> saved = [];
        foreach ((string title, string? body) in cases)
        {
            app.Time.Advance(TimeSpan.FromMinutes(1));
            Note note = await app.AddNoteAsync(title, body);
            saved[note.Id] = note;
        }

        NoteSummaryPage page = await app.Notes.SearchPageAsync(null, skip: 0, take: 10);

        Assert.Equal(cases.Length, page.TotalCount);
        Assert.Equal(cases.Length, page.Items.Count);
        foreach (NoteSummary summary in page.Items)
        {
            Note full = saved[summary.Id];
            if (summary.BodyPreview is not null)
            {
                Assert.True(summary.BodyPreview.Length <= NoteService.BodyPreviewLength);
            }

            Assert.Equal(Format.Excerpt(full.Body), Format.Excerpt(summary.BodyPreview));
        }
    }

    [Fact]
    public async Task SearchPage_HandlesBoundaryArgumentsGracefully()
    {
        await app.AddNoteAsync("Only note", "Body");

        NoteSummaryPage zeroTake = await app.Notes.SearchPageAsync(null, skip: 0, take: 0);
        NoteSummaryPage pastEnd = await app.Notes.SearchPageAsync(null, skip: 5, take: 10);
        NoteSummaryPage negativeArgs = await app.Notes.SearchPageAsync(null, skip: -3, take: -2);

        Assert.Equal(1, zeroTake.TotalCount);
        Assert.Empty(zeroTake.Items);

        Assert.Equal(1, pastEnd.TotalCount);
        Assert.Empty(pastEnd.Items);

        Assert.Equal(1, negativeArgs.TotalCount);
        Assert.Empty(negativeArgs.Items);
    }

    [Fact]
    public async Task Delete_ANoteTheServerNeverSaw_RemovesIt()
    {
        Note note = await app.AddNoteAsync();
        Note other = await app.AddNoteAsync("Other");

        await app.Notes.DeleteAsync(note.Id);

        Assert.Null(await app.RawAsync<Note>(note.Id));
        Assert.NotNull(await app.RawAsync<Note>(other.Id));
    }

    [Fact]
    public async Task Delete_ANoteTheServerKnows_LeavesATombstoneToReportLater()
    {
        Note note = await app.AddNoteAsync();
        await app.MarkEverythingSyncedAsync();

        await app.Notes.DeleteAsync(note.Id);

        Note tombstone = (await app.RawAsync<Note>(note.Id))!;
        Assert.True(tombstone.IsDeleted);
        Assert.Equal(SyncStatus.Pending, tombstone.SyncStatus);
        Assert.Empty(await app.Notes.SearchAsync(null));
        Assert.Null(await app.Notes.GetAsync(note.Id));
    }

    [Fact]
    public async Task EveryEdit_AnnouncesALocalChange()
    {
        List<ChangeOrigin> raised = [];
        app.DataChanges.Changed += raised.Add;

        Note note = await app.AddNoteAsync();
        await app.Notes.DeleteAsync(note.Id);

        Assert.Equal([ChangeOrigin.Local, ChangeOrigin.Local], raised);
    }

    [Fact]
    public async Task GetHomeSummary_WhenEmpty_ReturnsZeroCountsAndNoRecentNotes()
    {
        NoteHomeSummary summary = await app.Notes.GetHomeSummaryAsync();

        Assert.Equal(0, summary.TotalCount);
        Assert.Equal(0, summary.PendingCount);
        Assert.Empty(summary.RecentNotes);
    }

    [Fact]
    public async Task GetHomeSummary_CountsPendingAndExcludesSoftDeletedTombstones()
    {
        Note synced = await app.AddNoteAsync("Synced");
        app.Time.Advance(TimeSpan.FromMinutes(1));
        Note deletedAfterSync = await app.AddNoteAsync("Deleted after sync");
        await app.MarkEverythingSyncedAsync();

        app.Time.Advance(TimeSpan.FromMinutes(1));
        await app.Notes.DeleteAsync(deletedAfterSync.Id);

        app.Time.Advance(TimeSpan.FromMinutes(1));
        Note pending = await app.AddNoteAsync("Pending");

        NoteHomeSummary summary = await app.Notes.GetHomeSummaryAsync();

        Assert.Equal(2, summary.TotalCount);
        Assert.Equal(1, summary.PendingCount);
        Assert.Equal(
            [
                new NoteSummaryItem(pending.Id, pending.Title, pending.UpdatedAt, SyncStatus.Pending),
                new NoteSummaryItem(synced.Id, synced.Title, synced.UpdatedAt, SyncStatus.Synced)
            ],
            summary.RecentNotes);
    }

    [Fact]
    public async Task GetHomeSummary_ReturnsTopFiveOrderedByUpdatedAtDescending()
    {
        List<Note> created = [];
        for (int i = 1; i <= 7; i++)
        {
            if (i == 5) await app.MarkEverythingSyncedAsync();
            app.Time.Advance(TimeSpan.FromMinutes(1));
            created.Add(await app.AddNoteAsync($"Note {i}", new string('b', 100)));
        }

        NoteHomeSummary summary = await app.Notes.GetHomeSummaryAsync();

        Assert.Equal(7, summary.TotalCount);
        Assert.Equal(3, summary.PendingCount);
        Assert.Equal(5, summary.RecentNotes.Count);
        Assert.Equal(
            ["Note 7", "Note 6", "Note 5", "Note 4", "Note 3"],
            summary.RecentNotes.Select(n => n.Title));
        Assert.Equal(
            [SyncStatus.Pending, SyncStatus.Pending, SyncStatus.Pending, SyncStatus.Synced, SyncStatus.Synced],
            summary.RecentNotes.Select(n => n.SyncStatus));
        Assert.Equal(
            created.Skip(2).Reverse().Select(n => (n.Id, n.UpdatedAt)),
            summary.RecentNotes.Select(n => (n.Id, n.UpdatedAt)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task GetHomeSummary_WithZeroOrNegativeRecentCount_ReturnsCountsWithoutRecentNotes(int recentCount)
    {
        await app.AddNoteAsync("Synced");
        await app.MarkEverythingSyncedAsync();
        await app.AddNoteAsync("Pending");

        NoteHomeSummary summary = await app.Notes.GetHomeSummaryAsync(recentCount);

        Assert.Equal(2, summary.TotalCount);
        Assert.Equal(1, summary.PendingCount);
        Assert.Empty(summary.RecentNotes);
    }

    [Fact]
    public async Task GetHomeSummary_DoesNotQueryBodyColumn_AndSkipsRowQueryWhenRecentCountIsNonPositive()
    {
        SqlCaptureInterceptor interceptor = new();
        await using ClientHarness traced = new(configureServices: services =>
            services.AddDbContextFactory<MobileDbContext>((provider, db) =>
                db.UseSqlite($"Data Source={provider.GetRequiredService<IOptions<MobileClientOptions>>().Value.DatabasePath}")
                    .AddInterceptors(interceptor)));

        await traced.AddNoteAsync("First", new string('x', 4000));
        await traced.MarkEverythingSyncedAsync();
        traced.Time.Advance(TimeSpan.FromMinutes(1));
        await traced.AddNoteAsync("Second", new string('y', 4000));

        interceptor.Commands.Clear();
        NoteHomeSummary summary = await traced.Notes.GetHomeSummaryAsync(5);

        Assert.Equal(2, summary.TotalCount);
        Assert.Equal(1, summary.PendingCount);
        Assert.Equal(2, summary.RecentNotes.Count);
        Assert.Equal(3, interceptor.Commands.Count);
        Assert.All(interceptor.Commands, sql => Assert.DoesNotContain("Body", sql, StringComparison.OrdinalIgnoreCase));

        interceptor.Commands.Clear();
        NoteHomeSummary countsOnly = await traced.Notes.GetHomeSummaryAsync(0);

        Assert.Equal(2, countsOnly.TotalCount);
        Assert.Equal(1, countsOnly.PendingCount);
        Assert.Empty(countsOnly.RecentNotes);
        Assert.Equal(2, interceptor.Commands.Count);
        Assert.All(interceptor.Commands, sql => Assert.DoesNotContain("Body", sql, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class SqlCaptureInterceptor : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
