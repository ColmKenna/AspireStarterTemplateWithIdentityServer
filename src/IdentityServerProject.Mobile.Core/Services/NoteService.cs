using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using IdentityServerProject.Mobile.Core.Data;
using IdentityServerProject.Mobile.Core.Domain;

namespace IdentityServerProject.Mobile.Core.Services;

public sealed class NoteService(LocalDatabase database, LocalDataChanges changes, TimeProvider time) : INoteService
{
    internal const int BodyPreviewLength = 160;

    public async Task<IReadOnlyList<Note>> SearchAsync(string? term, CancellationToken cancellationToken = default)
    {
        await using MobileDbContext context = await database.OpenAsync(cancellationToken);
        IQueryable<Note> query = BuildSearchQuery(context, term);

        return await query.OrderByDescending(n => n.UpdatedAt).ToListAsync(cancellationToken);
    }

    public async Task<NoteSummaryPage> SearchPageAsync(string? term, int skip, int take, CancellationToken cancellationToken = default)
    {
        int safeSkip = Math.Max(0, skip);
        int safeTake = Math.Max(0, take);

        await using MobileDbContext context = await database.OpenAsync(cancellationToken);
        IQueryable<Note> query = BuildSearchQuery(context, term);

        int totalCount = await query.CountAsync(cancellationToken);
        if (safeTake == 0 || safeSkip >= totalCount)
        {
            return new NoteSummaryPage([], totalCount);
        }

        List<NoteSummary> items = await query
            .OrderByDescending(n => n.UpdatedAt)
            .Skip(safeSkip)
            .Take(safeTake)
            .Select(n => new NoteSummary(
                n.Id,
                n.Title,
                n.Body != null ? n.Body.Substring(0, BodyPreviewLength) : null,
                n.SyncStatus,
                n.UpdatedAt))
            .ToListAsync(cancellationToken);

        return new NoteSummaryPage(items, totalCount);
    }

    private static IQueryable<Note> BuildSearchQuery(MobileDbContext context, string? term)
    {
        IQueryable<Note> query = context.Notes.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(term))
        {
            string pattern = LikePattern.Contains(term.Trim());
            query = query.Where(n =>
                EF.Functions.Like(n.Title, pattern, LikePattern.Escape)
                || (n.Body != null && EF.Functions.Like(n.Body, pattern, LikePattern.Escape)));
        }

        return query;
    }

    public async Task<NoteHomeSummary> GetHomeSummaryAsync(int recentCount = 5, CancellationToken cancellationToken = default)
    {
        await using MobileDbContext context = await database.OpenAsync(cancellationToken);
        IQueryable<Note> notes = context.Notes.AsNoTracking();

        int totalCount = await notes.CountAsync(cancellationToken);
        int pendingCount = await notes.CountAsync(n => n.SyncStatus == SyncStatus.Pending, cancellationToken);
        IReadOnlyList<NoteSummaryItem> recentNotes = recentCount > 0
            ? await notes
                .OrderByDescending(n => n.UpdatedAt)
                .Take(recentCount)
                .Select(n => new NoteSummaryItem(n.Id, n.Title, n.UpdatedAt, n.SyncStatus))
                .ToListAsync(cancellationToken)
            : [];

        return new NoteHomeSummary(totalCount, pendingCount, recentNotes);
    }

    public async Task<Note?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using MobileDbContext context = await database.OpenAsync(cancellationToken);
        return await context.Notes.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id, cancellationToken);
    }

    public async Task<Note> SaveAsync(Note note, CancellationToken cancellationToken = default)
    {
        note.Title = note.Title?.Trim() ?? string.Empty;
        note.Body = RecordStamps.Clean(note.Body);
        RecordStamps.ValidateOrThrow(note);

        await using MobileDbContext context = await database.OpenAsync(cancellationToken);
        DateTimeOffset now = time.GetUtcNow();
        Note stored;

        if (note.Id == Guid.Empty)
        {
            stored = new Note();
            stored.CopyEditableFieldsFrom(note);
            RecordStamps.ForCreate(stored, now);
            context.Notes.Add(stored);
        }
        else
        {
            stored = await context.Notes.SingleOrDefaultAsync(n => n.Id == note.Id, cancellationToken)
                     ?? throw new ValidationException("This note no longer exists.");
            stored.CopyEditableFieldsFrom(note);
            RecordStamps.ForEdit(stored, now);
        }

        await context.SaveChangesAsync(cancellationToken);
        changes.Raise(ChangeOrigin.Local);
        return stored.Clone();
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using MobileDbContext context = await database.OpenAsync(cancellationToken);
        Note? note = await context.Notes.SingleOrDefaultAsync(n => n.Id == id, cancellationToken);
        if (note is null) return;

        RecordStamps.Delete(context.Notes, note, time.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken);
        changes.Raise(ChangeOrigin.Local);
    }
}
