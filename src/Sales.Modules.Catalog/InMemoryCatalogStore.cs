using System.Collections.Concurrent;
using Sales.Modules.Catalog.Contracts;

namespace Sales.Modules.Catalog;

/// <summary>
///     Thread-safe in-memory store for catalog items, implementing <see cref="ICatalogItemLookup" />
///     so sibling modules read catalog data exclusively through the contracts boundary.
/// </summary>
internal sealed class InMemoryCatalogStore : ICatalogItemLookup
{
    public static readonly Guid StarterPackId = Guid.Parse("11111111-1111-1111-1111-111111111101");
    public static readonly Guid ProLicenseId = Guid.Parse("11111111-1111-1111-1111-111111111102");
    public static readonly Guid EnterpriseSupportId = Guid.Parse("11111111-1111-1111-1111-111111111103");

    private readonly ConcurrentDictionary<Guid, CatalogItemSummary> _items = new();
    private readonly Lock _skuGate = new();

    public InMemoryCatalogStore()
    {
        Seed(new CatalogItemSummary(StarterPackId, "SKU-100", "Sales Starter Pack", 49.00m));
        Seed(new CatalogItemSummary(ProLicenseId, "SKU-200", "Sales Pro Seat", 149.00m));
        Seed(new CatalogItemSummary(EnterpriseSupportId, "SKU-300", "Enterprise Support Add-On", 499.00m));
    }

    private void Seed(CatalogItemSummary item) => _items.TryAdd(item.Id, item);

    public IReadOnlyList<CatalogItemSummary> List() =>
        _items.Values.OrderBy(item => item.Sku, StringComparer.OrdinalIgnoreCase).ToArray();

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
            if (_items.Values.Any(existing =>
                    string.Equals(existing.Sku, normalizedSku, StringComparison.OrdinalIgnoreCase)))
                return CatalogCreateResult.DuplicateSku(normalizedSku);

            var created = new CatalogItemSummary(Guid.NewGuid(), normalizedSku, normalizedName, unitPrice);
            _items[created.Id] = created;
            return CatalogCreateResult.Created(created);
        }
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
