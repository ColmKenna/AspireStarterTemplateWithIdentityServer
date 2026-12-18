using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using IdentityServerProject.Mobile.Core.Data;
using IdentityServerProject.Mobile.Core.Domain;
using IdentityServerProject.Mobile.Core.Sync;
using IdentityServerProject.Mobile.Core.Sync.Contract;
using IdentityServerProject.Mobile.Core.UnitTests.Infrastructure;

namespace IdentityServerProject.Mobile.Core.UnitTests.Sync;

public sealed class SyncEngineTests : IAsyncLifetime
{
    private readonly ClientHarness app = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await app.DisposeAsync();

    private static PushResponse Accept(PushRequest request, string version = "s1") =>
        new(request.Changes.Select(c => new PushResult(c.Kind, c.Id, PushOutcome.Accepted, version, null, null)).ToList());

    private static SyncRecord ServerNote(Guid id, string title, string version = "s5", bool deleted = false)
    {
        SyncRecord record = SyncRecordMapper.ToRecord(new Note
        {
            Id = id, Title = title, CreatedAt = DateTimeOffset.UnixEpoch, UpdatedAt = DateTimeOffset.UnixEpoch.AddDays(1),
            IsDeleted = deleted, ServerVersion = version
        });
        return record;
    }

    // ---- Push ----

    [Fact]
    public async Task Push_SendsEverythingPending_OldestEditFirst_AndMarksItSynced()
    {
        Note first = await app.AddNoteAsync("First");
        app.Time.Advance(TimeSpan.FromMinutes(1));
        Note second = await app.AddNoteAsync("Second");
        app.Api.OnPush = request => Accept(request, "s1");

        SyncRunResult result = await app.Engine.RunAsync(CancellationToken.None);

        PushRequest sent = Assert.Single(app.Api.Pushes);
        Assert.Equal([first.Id, second.Id], sent.Changes.Select(c => c.Id));
        Assert.All(sent.Changes, c => Assert.Equal(SyncEntityKind.Note, c.Kind));
        Assert.Equal(2, result.Accepted);

        foreach (Guid id in new[] { first.Id, second.Id })
        {
            Note stored = (await app.RawAsync<Note>(id))!;
            Assert.Equal(SyncStatus.Synced, stored.SyncStatus);
            Assert.Equal("s1", stored.ServerVersion);
        }
    }

    [Fact]
    public async Task Push_NothingPending_DoesNotCallThePushEndpoint()
    {
        await app.AddNoteAsync();
        await app.MarkEverythingSyncedAsync();

        await app.Engine.RunAsync(CancellationToken.None);

        Assert.Empty(app.Api.Pushes);
    }

    [Fact]
    public async Task Push_SendsTheVersionTheDeviceLastSaw_AndNoneForNewRecords()
    {
        Note known = await app.AddNoteAsync("Known");
        await app.MarkEverythingSyncedAsync("v7");
        Note edit = (await app.Notes.GetAsync(known.Id))!;
        edit.Title = "Known (edited)";
        await app.Notes.SaveAsync(edit);
        Note fresh = await app.AddNoteAsync("Fresh");

        await app.Engine.RunAsync(CancellationToken.None);

        IReadOnlyList<SyncRecord> changes = app.Api.Pushes.Single().Changes;
        Assert.Equal("v7", changes.Single(c => c.Id == known.Id).Version);
        Assert.Null(changes.Single(c => c.Id == fresh.Id).Version);
    }

    [Fact]
    public async Task Push_ADeleteTheServerAcknowledged_IsRemovedFromTheDevice()
    {
        Note note = await app.AddNoteAsync();
        await app.MarkEverythingSyncedAsync();
        await app.Notes.DeleteAsync(note.Id);
        app.Api.OnPush = request => Accept(request, "s2");

        await app.Engine.RunAsync(CancellationToken.None);

        SyncRecord sent = app.Api.Pushes.Single().Changes.Single();
        Assert.True(sent.Deleted);
        Assert.Null(sent.Data);
        Assert.Null(await app.RawAsync<Note>(note.Id));
    }

    [Fact]
    public async Task Push_ARecordEditedWhileTheRequestWasInFlight_IsNotMarkedSynced()
    {
        Note note = await app.AddNoteAsync("Original");
        app.Api.OnPush = request =>
        {
            // The user keeps typing while the phone is talking to the server.
            app.Time.Advance(TimeSpan.FromSeconds(10));
            Note edit = app.Notes.GetAsync(note.Id).GetAwaiter().GetResult()!;
            edit.Title = "Edited meanwhile";
            app.Notes.SaveAsync(edit).GetAwaiter().GetResult();
            return Accept(request, "s2");
        };

        await app.Engine.RunAsync(CancellationToken.None);

        Note stored = (await app.RawAsync<Note>(note.Id))!;
        Assert.Equal("Edited meanwhile", stored.Title);
        Assert.Equal(SyncStatus.Pending, stored.SyncStatus);
        Assert.Equal("s2", stored.ServerVersion); // the next push is based on what the server now holds
    }

    [Fact]
    public async Task Push_AConflict_ReplacesTheLocalCopyWithTheServers()
    {
        Note note = await app.AddNoteAsync("Mine");
        app.Api.OnPush = request => new PushResponse(
        [
            new PushResult(SyncEntityKind.Note, note.Id, PushOutcome.Conflict, null,
                ServerNote(note.Id, "Theirs", "s9"), null)
        ]);

        SyncRunResult result = await app.Engine.RunAsync(CancellationToken.None);

        Note stored = (await app.RawAsync<Note>(note.Id))!;
        Assert.Equal(1, result.Conflicts);
        Assert.Equal("Theirs", stored.Title);
        Assert.Equal("s9", stored.ServerVersion);
        Assert.Equal(SyncStatus.Synced, stored.SyncStatus);
    }

    [Fact]
    public async Task Push_AConflictOnARecordEditedAgainSince_KeepsTheNewerEditOnTheServersVersion()
    {
        Note note = await app.AddNoteAsync("First edit");
        app.Api.OnPush = request =>
        {
            app.Time.Advance(TimeSpan.FromSeconds(10));
            Note edit = app.Notes.GetAsync(note.Id).GetAwaiter().GetResult()!;
            edit.Title = "Second edit";
            app.Notes.SaveAsync(edit).GetAwaiter().GetResult();
            return new PushResponse(
            [
                new PushResult(SyncEntityKind.Note, note.Id, PushOutcome.Conflict, null,
                    ServerNote(note.Id, "Theirs", "s9"), null)
            ]);
        };

        SyncRunResult result = await app.Engine.RunAsync(CancellationToken.None);

        Note stored = (await app.RawAsync<Note>(note.Id))!;
        Assert.Equal(0, result.Conflicts);
        Assert.Equal("Second edit", stored.Title);
        Assert.Equal(SyncStatus.Pending, stored.SyncStatus);
        Assert.Equal("s9", stored.ServerVersion);
    }

    [Fact]
    public async Task Push_ARefusal_IsRecordedAndNotRetriedUntilTheUserEditsTheRecord()
    {
        Note note = await app.AddNoteAsync("Duplicate");
        app.Api.OnPush = request => new PushResponse(
        [
            new PushResult(SyncEntityKind.Note, note.Id, PushOutcome.Rejected, null, null, "Title already exists")
        ]);

        SyncRunResult first = await app.Engine.RunAsync(CancellationToken.None);
        await app.Engine.RunAsync(CancellationToken.None);

        Note stored = (await app.RawAsync<Note>(note.Id))!;
        Assert.Equal(1, first.Rejected);
        Assert.Equal("Title already exists", stored.SyncError);
        Assert.Equal(SyncStatus.Pending, stored.SyncStatus);
        Assert.Single(app.Api.Pushes); // the second run had nothing to send

        Note edit = (await app.Notes.GetAsync(note.Id))!;
        edit.Title = "Unique";
        await app.Notes.SaveAsync(edit);
        await app.Engine.RunAsync(CancellationToken.None);

        Assert.Equal(2, app.Api.Pushes.Count);
    }

    [Fact]
    public async Task Push_AServerThatAcknowledgesNothing_IsNotAskedAgainInALoop()
    {
        await app.AddNoteAsync();
        app.Api.OnPush = _ => new PushResponse([]);

        await app.Engine.RunAsync(CancellationToken.None);

        Assert.Single(app.Api.Pushes);
    }

    [Fact]
    public async Task Push_MoreThanOneBatchOfChanges_IsSentInBatches()
    {
        for (int i = 0; i < SyncEngine.PushBatchSize + 5; i++) await app.AddNoteAsync($"Note {i}");
        app.Api.OnPush = request => Accept(request);

        SyncRunResult result = await app.Engine.RunAsync(CancellationToken.None);

        Assert.Equal([SyncEngine.PushBatchSize, 5], app.Api.Pushes.Select(p => p.Changes.Count));
        Assert.Equal(SyncEngine.PushBatchSize + 5, result.Accepted);
    }

    // ---- Pull ----

    [Fact]
    public async Task Pull_StoresServerRecordsAsSynced_AndResumesFromTheCursorNextTime()
    {
        Guid noteId = Guid.NewGuid();
        app.Api.OnPull = (cursor, _) => cursor is null
            ? new PullResponse([ServerNote(noteId, "From server", "s5")], "cursor-1", false)
            : new PullResponse([], cursor, false);

        SyncRunResult first = await app.Engine.RunAsync(CancellationToken.None);
        await app.Engine.RunAsync(CancellationToken.None);

        Note stored = (await app.RawAsync<Note>(noteId))!;
        Assert.Equal(1, first.Pulled);
        Assert.Equal("From server", stored.Title);
        Assert.Equal(SyncStatus.Synced, stored.SyncStatus);
        Assert.Equal("s5", stored.ServerVersion);
        Assert.Equal([null, "cursor-1"], app.Api.Pulls.Select(p => p.Cursor));
        Assert.Equal("cursor-1", await app.Database.GetMetadataAsync(LocalDatabase.PullCursorKey));
    }

    [Fact]
    public async Task Pull_NeverOverwritesARecordWithUnpushedLocalEdits()
    {
        Note note = await app.AddNoteAsync("Mine");
        app.Api.OnPull = (_, _) => new PullResponse([ServerNote(note.Id, "Theirs", "s5")], "c", false);

        SyncRunResult result = await app.Engine.RunAsync(CancellationToken.None);

        Note stored = (await app.RawAsync<Note>(note.Id))!;
        Assert.Equal(0, result.Pulled);
        Assert.Equal("Mine", stored.Title);
        Assert.Equal(SyncStatus.Pending, stored.SyncStatus);
    }

    [Fact]
    public async Task Pull_ADeleteFromTheServer_RemovesTheLocalCopy()
    {
        Note note = await app.AddNoteAsync();
        await app.MarkEverythingSyncedAsync();
        app.Api.OnPull = (_, _) => new PullResponse([ServerNote(note.Id, "x", "s6", deleted: true)], "c", false);

        await app.Engine.RunAsync(CancellationToken.None);

        Assert.Null(await app.RawAsync<Note>(note.Id));
    }

    [Fact]
    public async Task Pull_ASecondPageIsRequestedWhileTheServerHasMore()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        app.Api.OnPull = (cursor, _) => cursor switch
        {
            null => new PullResponse([ServerNote(a, "A")], "page-1", true),
            "page-1" => new PullResponse([ServerNote(b, "B")], "page-2", false),
            _ => new PullResponse([], cursor, false)
        };

        SyncRunResult result = await app.Engine.RunAsync(CancellationToken.None);

        Assert.Equal(2, result.Pulled);
        Assert.Equal([null, "page-1"], app.Api.Pulls.Select(p => p.Cursor));
        Assert.Equal("page-2", await app.Database.GetMetadataAsync(LocalDatabase.PullCursorKey));
    }

    [Fact]
    public async Task Pull_ARecordSeenTwiceInOnePage_IsStoredOnceInItsLatestState()
    {
        Guid id = Guid.NewGuid();
        app.Api.OnPull = (_, _) => new PullResponse([ServerNote(id, "Old", "s1"), ServerNote(id, "New", "s2")], "c", false);

        await app.Engine.RunAsync(CancellationToken.None);

        Assert.Equal("New", (await app.RawAsync<Note>(id))!.Title);
    }

    [Fact]
    public async Task Pull_AnUnreadableRecord_IsSkipped_AndTheCursorStillAdvances()
    {
        Guid good = Guid.NewGuid(), bad = Guid.NewGuid();
        SyncRecord unreadable = ServerNote(bad, "ignored") with { Data = JsonDocument.Parse("""{"body":"no title"}""").RootElement };
        app.Api.OnPull = (_, _) => new PullResponse([unreadable, ServerNote(good, "Fine")], "c", false);

        SyncRunResult result = await app.Engine.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Pulled);
        Assert.Null(await app.RawAsync<Note>(bad));
        Assert.Equal("Fine", (await app.RawAsync<Note>(good))!.Title);
        Assert.Equal("c", await app.Database.GetMetadataAsync(LocalDatabase.PullCursorKey));
    }

    // ---- Notifications ----

    [Fact]
    public async Task Run_AnnouncesASyncOriginChange_OnlyWhenSomethingChanged()
    {
        List<ChangeOrigin> raised = [];
        app.DataChanges.Changed += raised.Add;

        await app.Engine.RunAsync(CancellationToken.None);
        Assert.Empty(raised);

        app.Api.OnPull = (_, _) => new PullResponse([ServerNote(Guid.NewGuid(), "New")], "c", false);
        await app.Engine.RunAsync(CancellationToken.None);

        Assert.Equal([ChangeOrigin.Sync], raised);
    }

    [Fact]
    public async Task Run_WhenThePushFails_NothingIsMarkedSynced_AndThePullIsNotAttempted()
    {
        Note note = await app.AddNoteAsync();
        app.Api.OnPush = _ => throw new HttpRequestException("connection reset");

        await Assert.ThrowsAsync<HttpRequestException>(() => app.Engine.RunAsync(CancellationToken.None));

        Assert.Equal(SyncStatus.Pending, (await app.RawAsync<Note>(note.Id))!.SyncStatus);
        Assert.Empty(app.Api.Pulls);
    }

    // ---- Batch prefetching ----

    [Fact]
    public async Task Push_FullBatchWithConflicts_PrefetchesLocalEntitiesInConstantQueries()
    {
        SelectCounterInterceptor interceptor = new();
        await using ClientHarness instrumented = CreateInstrumentedHarness(interceptor);

        // 10 tombstones (synced then deleted) + 90 pending notes = 100 pending records in one full batch.
        List<Note> tombstones = [];
        for (int i = 0; i < 10; i++)
        {
            instrumented.Time.Advance(TimeSpan.FromMilliseconds(1));
            tombstones.Add(await instrumented.AddNoteAsync($"Tombstone {i}"));
        }
        await instrumented.MarkEverythingSyncedAsync("s1");
        foreach (Note tombstone in tombstones)
        {
            instrumented.Time.Advance(TimeSpan.FromMilliseconds(1));
            await instrumented.Notes.DeleteAsync(tombstone.Id);
        }

        List<Note> notes = [];
        for (int i = 0; i < SyncEngine.PushBatchSize - tombstones.Count; i++)
        {
            instrumented.Time.Advance(TimeSpan.FromMilliseconds(1));
            notes.Add(await instrumented.AddNoteAsync($"Note {i}"));
        }

        HashSet<Guid> tombstoneIds = tombstones.Select(t => t.Id).ToHashSet();
        Guid inFlightConflictId = notes[0].Id;
        HashSet<Guid> uneditedConflictIds = notes.Skip(1).Take(39).Select(n => n.Id).ToHashSet();
        HashSet<Guid> rejectedIds = notes.Skip(40).Take(10).Select(n => n.Id).ToHashSet();

        int pushCall = 0;
        int batch1NotesSelects = 0;
        int batch1PrefetchSelects = 0;
        instrumented.Api.OnPush = request =>
        {
            pushCall++;
            if (pushCall == 1)
            {
                // Simulate an in-flight edit on one conflicted record while the push request is in flight.
                instrumented.Time.Advance(TimeSpan.FromSeconds(10));
                Note edited = instrumented.Notes.GetAsync(inFlightConflictId).GetAwaiter().GetResult()!;
                edited.Title = "Edited in flight";
                instrumented.Notes.SaveAsync(edited).GetAwaiter().GetResult();

                List<PushResult> results = request.Changes.Select(c =>
                {
                    if (c.Id == inFlightConflictId || uneditedConflictIds.Contains(c.Id))
                        return new PushResult(c.Kind, c.Id, PushOutcome.Conflict, null, ServerNote(c.Id, $"Server {c.Id}", "s9"), null);
                    if (rejectedIds.Contains(c.Id))
                        return new PushResult(c.Kind, c.Id, PushOutcome.Rejected, null, null, "Rejected");
                    return new PushResult(c.Kind, c.Id, PushOutcome.Accepted, "s2", null, null);
                }).ToList();

                // Reset right before PushAsync opens its context and applies the 100 results.
                interceptor.Reset();
                return new PushResponse(results);
            }

            // Batch 2 receives only the rebased in-flight edit. Record batch 1's query counts and stop pushing.
            batch1NotesSelects = interceptor.NotesSelects;
            batch1PrefetchSelects = interceptor.PrefetchNotesSelects;
            return new PushResponse([]);
        };

        SyncRunResult result = await instrumented.Engine.RunAsync(CancellationToken.None);

        Assert.Equal(50, result.Accepted);
        Assert.Equal(39, result.Conflicts);
        Assert.Equal(10, result.Rejected);

        // Batch 1 (100 results: 50 accepted incl. 10 tombstones, 39 unedited conflicts, 1 in-flight conflict, 10 rejected):
        // exactly 1 batch-prefetch SELECT on Notes (plus 1 snapshot SELECT for batch 2).
        Assert.Equal(1, batch1PrefetchSelects);
        Assert.Equal(2, batch1NotesSelects);

        foreach (Guid id in tombstoneIds) Assert.Null(await instrumented.RawAsync<Note>(id));
        foreach (Guid id in uneditedConflictIds)
        {
            Note stored = (await instrumented.RawAsync<Note>(id))!;
            Assert.Equal($"Server {id}", stored.Title);
            Assert.Equal("s9", stored.ServerVersion);
            Assert.Equal(SyncStatus.Synced, stored.SyncStatus);
        }
        foreach (Guid id in rejectedIds)
        {
            Note stored = (await instrumented.RawAsync<Note>(id))!;
            Assert.Equal("Rejected", stored.SyncError);
            Assert.Equal(SyncStatus.Pending, stored.SyncStatus);
        }

        Note inFlight = (await instrumented.RawAsync<Note>(inFlightConflictId))!;
        Assert.Equal("Edited in flight", inFlight.Title);
        Assert.Equal("s9", inFlight.ServerVersion);
        Assert.Equal(SyncStatus.Pending, inFlight.SyncStatus);
    }

    [Fact]
    public async Task Pull_FullPage_PrefetchesLocalEntitiesInConstantQueries()
    {
        SelectCounterInterceptor interceptor = new();
        await using ClientHarness instrumented = CreateInstrumentedHarness(interceptor);

        List<SyncRecord> page = new(SyncEngine.PullPageSize);

        // 50 synced notes updated by server + 50 synced notes deleted by server
        List<Guid> updatedIds = [];
        List<Guid> deletedIds = [];
        for (int i = 0; i < 50; i++)
        {
            Note note = await instrumented.AddNoteAsync($"Old {i}");
            updatedIds.Add(note.Id);
            page.Add(ServerNote(note.Id, $"Updated {i}", "s10"));
        }
        for (int i = 0; i < 50; i++)
        {
            Note note = await instrumented.AddNoteAsync($"ToDelete {i}");
            deletedIds.Add(note.Id);
            page.Add(ServerNote(note.Id, $"Deleted {i}", "s10", deleted: true));
        }
        await instrumented.MarkEverythingSyncedAsync("s1");

        // 10 pending local notes that must not be overwritten by pull
        List<Guid> pendingIds = [];
        for (int i = 0; i < 10; i++)
        {
            Note note = await instrumented.AddNoteAsync($"LocalPending {i}");
            pendingIds.Add(note.Id);
            page.Add(ServerNote(note.Id, $"ServerOverwrite {i}", "s10"));
        }

        // 90 brand-new notes from server
        List<Guid> insertedIds = [];
        for (int i = 0; i < 90; i++)
        {
            Guid id = Guid.NewGuid();
            insertedIds.Add(id);
            page.Add(ServerNote(id, $"New {i}", "s10"));
        }

        // Keep pending notes pending during push so pull exercises the pending-skip branch.
        instrumented.Api.OnPush = _ => new PushResponse([]);
        instrumented.Api.OnPull = (_, _) =>
        {
            interceptor.Reset();
            return new PullResponse(page, "cursor-200", false);
        };

        SyncRunResult result = await instrumented.Engine.RunAsync(CancellationToken.None);

        Assert.Equal(190, result.Pulled);
        Assert.Equal(1, interceptor.NotesSelects);
        Assert.Equal("cursor-200", await instrumented.Database.GetMetadataAsync(LocalDatabase.PullCursorKey));

        Assert.Equal("Updated 0", (await instrumented.RawAsync<Note>(updatedIds[0]))!.Title);
        Assert.Null(await instrumented.RawAsync<Note>(deletedIds[0]));
        Assert.Equal("LocalPending 0", (await instrumented.RawAsync<Note>(pendingIds[0]))!.Title);
        Assert.Equal("New 0", (await instrumented.RawAsync<Note>(insertedIds[0]))!.Title);
    }

    [Fact]
    public async Task Pull_AnUnknownRecordKind_IsSkipped_AndTheCursorStillAdvances()
    {
        Guid goodId = Guid.NewGuid();
        SyncRecord unknownUpsert = ServerNote(Guid.NewGuid(), "Unknown") with { Kind = (SyncEntityKind)999 };
        SyncRecord unknownDelete = ServerNote(Guid.NewGuid(), "UnknownDelete", deleted: true) with { Kind = (SyncEntityKind)999 };

        app.Api.OnPull = (_, _) => new PullResponse([unknownUpsert, unknownDelete, ServerNote(goodId, "Valid")], "cursor-ok", false);

        SyncRunResult result = await app.Engine.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Pulled);
        Assert.Equal("Valid", (await app.RawAsync<Note>(goodId))!.Title);
        Assert.Equal("cursor-ok", await app.Database.GetMetadataAsync(LocalDatabase.PullCursorKey));
    }

    private static ClientHarness CreateInstrumentedHarness(SelectCounterInterceptor interceptor) =>
        new(configureServices: services =>
            services.AddDbContextFactory<MobileDbContext>((provider, db) =>
                db.UseSqlite($"Data Source={provider.GetRequiredService<IOptions<MobileClientOptions>>().Value.DatabasePath}")
                  .AddInterceptors(interceptor)));

    private sealed class SelectCounterInterceptor : DbCommandInterceptor
    {
        public int NotesSelects;
        public int PrefetchNotesSelects;

        public void Reset()
        {
            NotesSelects = 0;
            PrefetchNotesSelects = 0;
        }

        private void Record(DbCommand command)
        {
            string sql = command.CommandText.TrimStart();
            if (sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                sql.Contains("\"Notes\"", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref NotesSelects);
                if (!sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase))
                    Interlocked.Increment(ref PrefetchNotesSelects);
            }
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
