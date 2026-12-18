using System.Security.Claims;
using Sales.Modules.Catalog;
using Sales.Modules.Catalog.Contracts;
using Sales.Modules.Shared;

namespace Sales.Api.UnitTests;

public sealed class CatalogStoreTests
{
    [Fact]
    public async Task SeededCatalog_ContainsStarterItems_AndLookupWorks()
    {
        var store = new InMemoryCatalogStore();

        IReadOnlyList<CatalogItemSummary> items = store.List();
        Assert.Equal(3, items.Count);

        CatalogItemSummary? found = await store.FindByIdAsync(InMemoryCatalogStore.StarterPackId);
        Assert.NotNull(found);
        Assert.Equal("SKU-100", found!.Sku);
    }

    [Fact]
    public void TryAdd_NormalizesSku_AndRejectsDuplicatesCaseInsensitively()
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

    [Theory]
    [InlineData("api", true)]
    [InlineData("openid profile api offline_access", true)]
    [InlineData("openid profile", false)]
    [InlineData("api.read", false)]
    public void HasRequiredScope_MatchesSpaceSeparatedTokens(string scopeClaimValue, bool expected)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("scope", scopeClaimValue)], "Test"));

        Assert.Equal(expected, SalesAuthPolicies.HasRequiredScope(principal));
    }

    [Fact]
    public void HasRequiredScope_MatchesAcrossMultipleScopeClaims()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("scope", "openid"),
            new Claim("scope", "api")
        ], "Test"));

        Assert.True(SalesAuthPolicies.HasRequiredScope(principal));
    }
}
