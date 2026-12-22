using System.Buffers;
using System.Buffers.Text;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

/// <summary>
///     Reads and adds catalog items. Sibling features read them through <see cref="ICatalogItemLookup" />.
/// </summary>
internal sealed class CatalogStore(OrderingDbContext db) : ICatalogItemLookup
{
    public const int DefaultPageLimit = 50;
    public const int MaxPageLimit = 200;

    private const byte CursorVersion = 1;
    private const int MaxCursorByteLength = 512;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public async Task<CatalogPage> ListAsync(
        int? limit,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        int effectiveLimit = limit ?? DefaultPageLimit;
        ArgumentOutOfRangeException.ThrowIfLessThan(effectiveLimit, 1, nameof(limit));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(effectiveLimit, MaxPageLimit, nameof(limit));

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

        if (items.Count <= effectiveLimit)
            return new CatalogPage(items, null);

        items.RemoveAt(effectiveLimit);
        return new CatalogPage(items, EncodeCursor(items[^1].Sku));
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
        if (string.IsNullOrEmpty(cursor))
            return false;

        int maxDecodedLength = Base64Url.GetMaxDecodedLength(cursor.Length);
        if (maxDecodedLength < 2 || maxDecodedLength > MaxCursorByteLength)
            return false;

        Span<byte> buffer = stackalloc byte[maxDecodedLength];
        if (Base64Url.DecodeFromChars(cursor.AsSpan(), buffer, out int charsConsumed, out int bytesWritten) != OperationStatus.Done ||
            charsConsumed != cursor.Length ||
            bytesWritten < 2)
            return false;

        if (buffer[0] != CursorVersion)
            return false;

        string sku;
        try
        {
            sku = StrictUtf8.GetString(buffer.Slice(1, bytesWritten - 1));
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

    private static string EncodeCursor(string sku)
    {
        int skuByteCount = StrictUtf8.GetByteCount(sku);
        int totalLength = 1 + skuByteCount;
        byte[]? rented = totalLength > MaxCursorByteLength ? ArrayPool<byte>.Shared.Rent(totalLength) : null;
        try
        {
            Span<byte> buffer = rented is not null
                ? rented.AsSpan(0, totalLength)
                : stackalloc byte[totalLength];

            buffer[0] = CursorVersion;
            StrictUtf8.GetBytes(sku.AsSpan(), buffer.Slice(1));
            return Base64Url.EncodeToString(buffer);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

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
