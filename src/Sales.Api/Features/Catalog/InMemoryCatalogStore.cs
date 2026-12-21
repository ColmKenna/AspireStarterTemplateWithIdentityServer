using System.Collections.Concurrent;
using System.Collections.ObjectModel;

namespace Sales.Api.Features.Catalog;

/// <summary>
///     Thread-safe in-memory store for catalog items, implementing <see cref="ICatalogItemLookup" />
///     so sibling features read catalog data exclusively through the contracts interface.
/// </summary>
internal sealed class InMemoryCatalogStore : ICatalogItemLookup
{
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
}

internal readonly record struct CatalogCreateResult(
    CatalogItemSummary? Item,
    bool IsDuplicateSku,
    string? ConflictingSku)
{
    public static CatalogCreateResult Created(CatalogItemSummary item) => new(item, false, null);

    public static CatalogCreateResult DuplicateSku(string sku) => new(null, true, sku);
}
