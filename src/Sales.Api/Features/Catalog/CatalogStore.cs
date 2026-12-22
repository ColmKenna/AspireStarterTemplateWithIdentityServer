using System.Text;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

/// <summary>
///     Reads and adds catalog items. Sibling features read them through <see cref="ICatalogItemLookup" />.
/// </summary>
internal sealed class CatalogStore(OrderingDbContext db) : ICatalogItemLookup
{
    public const int DefaultPageLimit = CursorPagination.DefaultPageLimit;
    public const int MaxPageLimit = CursorPagination.MaxPageLimit;

    private const int MaxCursorByteLength = 512;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public async Task<CatalogPage> ListAsync(
        int? limit,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        int effectiveLimit = CursorPagination.ResolveLimit(limit);

        IQueryable<CatalogItem> query = db.CatalogItems.AsNoTracking();
        if (cursor is not null)
        {
            if (!TryParseCursor(cursor, out CatalogCursor position))
                throw new ArgumentException("Cursor is invalid.", nameof(cursor));

            query = query.Where(item => string.Compare(item.Sku, position.Sku) > 0);
        }

        // One extra row shows whether another page follows, without a separate count.
        List<CatalogItemSummary> items = await query
            .OrderBy(item => item.Sku)
            .Take(effectiveLimit + 1)
            .Select(item => new CatalogItemSummary(item.Id, item.Sku, item.Name, item.UnitPrice))
            .ToListAsync(cancellationToken);

        bool hasMore = CursorPagination.TrimLookahead(items, effectiveLimit);
        return new CatalogPage(items, hasMore ? EncodeCursor(items[^1].Sku) : null);
    }

    public Task<CatalogItemSummary?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.CatalogItems.AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => new CatalogItemSummary(item.Id, item.Sku, item.Name, item.UnitPrice))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<CatalogCreateResult> TryAddAsync(
        string sku,
        string name,
        decimal unitPrice,
        CancellationToken cancellationToken = default)
    {
        string normalizedSku = sku.Trim().ToUpperInvariant();
        if (await SkuExistsAsync(normalizedSku, cancellationToken))
            return CatalogCreateResult.DuplicateSku(normalizedSku);

        var item = new CatalogItem
        {
            Id = Guid.CreateVersion7(),
            Sku = normalizedSku,
            Name = name.Trim(),
            UnitPrice = unitPrice
        };
        db.CatalogItems.Add(item);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.Entry(item).State = EntityState.Detached;

            // Another request can add the SKU after the check above. The unique index rejects this insert.
            if (await SkuExistsAsync(normalizedSku, cancellationToken))
                return CatalogCreateResult.DuplicateSku(normalizedSku);
            throw;
        }

        return CatalogCreateResult.Created(new CatalogItemSummary(item.Id, item.Sku, item.Name, item.UnitPrice));
    }

    private Task<bool> SkuExistsAsync(string sku, CancellationToken cancellationToken) =>
        db.CatalogItems.AnyAsync(item => item.Sku == sku, cancellationToken);

    internal static bool TryParseCursor(string? cursor, out CatalogCursor parsed)
    {
        parsed = default;
        Span<byte> buffer = stackalloc byte[MaxCursorByteLength];
        if (!CursorPagination.TryDecodeVersionedPayload(cursor, buffer, minPayloadLength: 1, out ReadOnlySpan<byte> payload))
            return false;

        string sku;
        try
        {
            sku = StrictUtf8.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(sku))
            return false;

        parsed = new CatalogCursor(sku);
        return true;
    }

    private static string EncodeCursor(string sku) =>
        CursorPagination.EncodeVersionedPayload(
            StrictUtf8.GetByteCount(sku),
            sku,
            static (payload, value) => StrictUtf8.GetBytes(value.AsSpan(), payload));

    internal readonly record struct CatalogCursor(string Sku);
}

internal readonly record struct CatalogCreateResult(
    CatalogItemSummary? Item,
    bool IsDuplicateSku,
    string? ConflictingSku)
{
    public static CatalogCreateResult Created(CatalogItemSummary item) => new(item, false, null);

    public static CatalogCreateResult DuplicateSku(string sku) => new(null, true, sku);
}
