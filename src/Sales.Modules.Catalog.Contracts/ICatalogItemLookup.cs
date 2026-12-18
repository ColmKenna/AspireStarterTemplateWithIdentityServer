namespace Sales.Modules.Catalog.Contracts;

/// <summary>
///     Cross-module contract for looking up catalog items without taking a direct assembly dependency
///     on <c>Sales.Modules.Catalog</c>. Swap the DI implementation for HTTP/gRPC when splitting services.
/// </summary>
public interface ICatalogItemLookup
{
    Task<CatalogItemSummary?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);
}
