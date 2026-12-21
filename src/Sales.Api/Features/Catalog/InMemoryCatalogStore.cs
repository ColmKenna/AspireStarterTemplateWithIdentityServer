using System.Buffers;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Text;

namespace Sales.Api.Features.Catalog;

/// <summary>
///     Thread-safe in-memory store for catalog items, implementing <see cref="ICatalogItemLookup" />
///     so sibling features read catalog data exclusively through the contracts interface.
/// </summary>
internal sealed class InMemoryCatalogStore : ICatalogItemLookup
{
    public const int DefaultPageLimit = 50;
    public const int MaxPageLimit = 200;

    private const byte CursorVersion = 1;
    private const int MaxCursorByteLength = 512;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static readonly Guid StarterPackId = Guid.Parse("11111111-1111-1111-1111-111111111101");
    public static readonly Guid ProLicenseId = Guid.Parse("11111111-1111-1111-1111-111111111102");
    public static readonly Guid EnterpriseSupportId = Guid.Parse("11111111-1111-1111-1111-111111111103");

    private readonly ConcurrentDictionary<Guid, CatalogItemSummary> _items = new();
    private readonly List<CatalogItemSummary> _orderedItems = [];
    private readonly Lock _skuGate = new();

    public InMemoryCatalogStore()
    {
        Seed(new CatalogItemSummary(StarterPackId, "SKU-100", "Sales Starter Pack", 49.00m));
        Seed(new CatalogItemSummary(ProLicenseId, "SKU-200", "Sales Pro Seat", 149.00m));
        Seed(new CatalogItemSummary(EnterpriseSupportId, "SKU-300", "Enterprise Support Add-On", 499.00m));
    }

    private void Seed(CatalogItemSummary item)
    {
        lock (_skuGate)
        {
            if (_items.TryAdd(item.Id, item))
                InsertOrderedLocked(item);
        }
    }

    public IReadOnlyList<CatalogItemSummary> List()
    {
        lock (_skuGate)
        {
            return _orderedItems.Count == 0 ? [] : _orderedItems.ToArray();
        }
    }

    public CatalogPage List(int? limit, string? cursor = null)
    {
        int effectiveLimit = limit ?? DefaultPageLimit;
        if (effectiveLimit is < 1 or > MaxPageLimit)
            throw new ArgumentOutOfRangeException(
                nameof(limit),
                effectiveLimit,
                $"Limit must be between 1 and {MaxPageLimit}.");

        CatalogCursor? parsedCursor = null;
        if (cursor is not null)
        {
            if (!TryParseCursor(cursor, out CatalogCursor decoded))
                throw new ArgumentException("Cursor is invalid.", nameof(cursor));

            parsedCursor = decoded;
        }

        lock (_skuGate)
        {
            int startIndex = parsedCursor.HasValue
                ? FindFirstIndexStrictlyAfterLocked(parsedCursor.Value.Sku)
                : 0;

            if (startIndex >= _orderedItems.Count)
                return new CatalogPage([], null);

            int take = Math.Min(effectiveLimit, _orderedItems.Count - startIndex);
            var items = new CatalogItemSummary[take];
            for (int i = 0; i < take; i++)
                items[i] = _orderedItems[startIndex + i];

            int lastReturnedIndex = startIndex + take - 1;
            string? nextCursor = lastReturnedIndex < _orderedItems.Count - 1
                ? EncodeCursor(_orderedItems[lastReturnedIndex].Sku)
                : null;

            return new CatalogPage(items, nextCursor);
        }
    }

    public Task<CatalogItemSummary?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_items.TryGetValue(id, out CatalogItemSummary? item) ? item : null);
    }

    public CatalogCreateResult TryAdd(string sku, string name, decimal unitPrice)
    {
        string normalizedSku = sku.Trim().ToUpperInvariant();
        string normalizedName = name.Trim();

        lock (_skuGate)
        {
            int insertIndex = FindInsertIndexOrExistingLocked(normalizedSku, out bool exists);
            if (exists)
                return CatalogCreateResult.DuplicateSku(normalizedSku);

            var created = new CatalogItemSummary(Guid.NewGuid(), normalizedSku, normalizedName, unitPrice);
            _items[created.Id] = created;
            _orderedItems.Insert(insertIndex, created);
            return CatalogCreateResult.Created(created);
        }
    }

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

    private void InsertOrderedLocked(CatalogItemSummary item)
    {
        if (_orderedItems.Count == 0 ||
            StringComparer.OrdinalIgnoreCase.Compare(_orderedItems[^1].Sku, item.Sku) < 0)
        {
            _orderedItems.Add(item);
            return;
        }

        int insertIndex = FindInsertIndexOrExistingLocked(item.Sku, out _);
        _orderedItems.Insert(insertIndex, item);
    }

    private int FindInsertIndexOrExistingLocked(string sku, out bool exists)
    {
        int low = 0;
        int high = _orderedItems.Count;
        while (low < high)
        {
            int mid = low + ((high - low) >> 1);
            int comparison = StringComparer.OrdinalIgnoreCase.Compare(_orderedItems[mid].Sku, sku);
            if (comparison == 0)
            {
                exists = true;
                return mid;
            }

            if (comparison < 0)
                low = mid + 1;
            else
                high = mid;
        }

        exists = false;
        return low;
    }

    private int FindFirstIndexStrictlyAfterLocked(string cursorSku)
    {
        int low = 0;
        int high = _orderedItems.Count;
        while (low < high)
        {
            int mid = low + ((high - low) >> 1);
            if (StringComparer.OrdinalIgnoreCase.Compare(_orderedItems[mid].Sku, cursorSku) <= 0)
                low = mid + 1;
            else
                high = mid;
        }

        return low;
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
