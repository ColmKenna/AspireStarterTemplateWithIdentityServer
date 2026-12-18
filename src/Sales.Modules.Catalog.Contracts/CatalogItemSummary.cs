namespace Sales.Modules.Catalog.Contracts;

/// <summary>
///     Public read model exposed by the Catalog module across module boundaries.
/// </summary>
public sealed record CatalogItemSummary(Guid Id, string Sku, string Name, decimal UnitPrice);
