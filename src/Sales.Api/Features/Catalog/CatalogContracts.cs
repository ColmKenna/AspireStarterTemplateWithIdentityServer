namespace Sales.Api.Features.Catalog;

/// <summary>
///     Public read model exposed by the Catalog feature.
/// </summary>
public sealed record CatalogItemSummary(Guid Id, string Sku, string Name, decimal UnitPrice);

public sealed record CreateCatalogItemRequest(string Sku, string Name, decimal UnitPrice);

/// <summary>
///     Lookup seam for catalog items so Orders stays decoupled from the Catalog store implementation.
/// </summary>
public interface ICatalogItemLookup
{
    Task<CatalogItemSummary?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);
}
