using Sales.Api.Features.Catalog;

namespace Sales.Api.UnitTests;

public sealed class CatalogStoreTests
{
    [Fact]
    public async Task Should_ContainStarterItemsAndLookupWorks_When_SeededCatalog()
    {
        var store = new InMemoryCatalogStore();

        IReadOnlyList<CatalogItemSummary> items = store.List();
        Assert.Equal(3, items.Count);

        CatalogItemSummary? found = await store.FindByIdAsync(InMemoryCatalogStore.StarterPackId);
        Assert.NotNull(found);
        Assert.Equal("SKU-100", found!.Sku);
    }

    [Fact]
    public void Should_NormalizeSkuAndRejectDuplicatesCaseInsensitively_When_TryAdd()
    {
        var store = new InMemoryCatalogStore();

        CatalogCreateResult created = store.TryAdd(" sku-900 ", " New Item ", 25.50m);
        Assert.False(created.IsDuplicateSku);
        Assert.Equal("SKU-900", created.Item!.Sku);
        Assert.Equal("New Item", created.Item.Name);

        CatalogCreateResult duplicate = store.TryAdd("SKU-900", "Another", 10m);
        Assert.True(duplicate.IsDuplicateSku);
        Assert.Null(duplicate.Item);
    }
}
