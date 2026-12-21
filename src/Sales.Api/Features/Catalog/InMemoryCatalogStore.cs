using System.Buffers;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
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
    private readonly Lock _skuGate = new();
    private readonly HashSet<string> _skus = new(StringComparer.OrdinalIgnoreCase);
    private CatalogItemSummary[] _sortedItems = [];
    private IReadOnlyList<CatalogItemSummary> _sortedSnapshot = ReadOnlyCollection<CatalogItemSummary>.Empty;

    public InMemoryCatalogStore()
    {
        Seed(
            new CatalogItemSummary(StarterPackId, "SKU-100", "Sales Starter Pack", 49.00m),
            new CatalogItemSummary(ProLicenseId, "SKU-200", "Sales Pro Seat", 149.00m),
            new CatalogItemSummary(EnterpriseSupportId, "SKU-300", "Enterprise Support Add-On", 499.00m));
    }

    private void Seed(params CatalogItemSummary[] items)
    {
        foreach (CatalogItemSummary item in items)
        {
            _items.TryAdd(item.Id, item);
            _skus.Add(item.Sku);
        }

        Array.Sort(items, static (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Sku, right.Sku));
        _sortedItems = items;
        Volatile.Write(ref _sortedSnapshot, Array.AsReadOnly(items));
    }

    public IReadOnlyList<CatalogItemSummary> List() => Volatile.Read(ref _sortedSnapshot);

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
            if (_skus.Contains(normalizedSku))
                return CatalogCreateResult.DuplicateSku(normalizedSku);

            var created = new CatalogItemSummary(Guid.NewGuid(), normalizedSku, normalizedName, unitPrice);
            CatalogItemSummary[] currentItems = _sortedItems;
            int insertIndex = FindInsertIndex(currentItems, normalizedSku);
            var nextItems = new CatalogItemSummary[currentItems.Length + 1];
            if (insertIndex > 0)
                Array.Copy(currentItems, 0, nextItems, 0, insertIndex);

            nextItems[insertIndex] = created;
            if (insertIndex < currentItems.Length)
                Array.Copy(currentItems, insertIndex, nextItems, insertIndex + 1, currentItems.Length - insertIndex);

            ReadOnlyCollection<CatalogItemSummary> nextSnapshot = Array.AsReadOnly(nextItems);

            _items[created.Id] = created;
            _skus.Add(normalizedSku);
            _sortedItems = nextItems;
            Volatile.Write(ref _sortedSnapshot, nextSnapshot);
            return CatalogCreateResult.Created(created);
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
