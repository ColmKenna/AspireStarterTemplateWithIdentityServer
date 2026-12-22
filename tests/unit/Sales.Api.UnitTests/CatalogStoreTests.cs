using System.Buffers.Text;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.UnitTests;

public sealed class CatalogStoreTests : IAsyncLifetime
{
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CatalogStore _store = null!;

    public async Task InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _store = new CatalogStore(_db);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_FindSampleItem_When_CatalogIsSeeded()
    {
        CatalogItemSummary? found = await _store.FindByIdAsync(SampleCatalog.StarterPackId);

        Assert.Equal(new CatalogItemSummary(SampleCatalog.StarterPackId, "SKU-100", "Sales Starter Pack", 49m), found);
        Assert.Null(await _store.FindByIdAsync(Guid.Empty));
    }

    [Fact]
    public async Task Should_LeaveCatalogAlone_When_SeedingAgain()
    {
        await _db.CatalogItems.Where(item => item.Id == SampleCatalog.ProLicenseId).ExecuteDeleteAsync();

        await SampleCatalog.SeedAsync(_db);

        Assert.Equal(["SKU-100", "SKU-300"], await ReadAllSkusAsync(limit: 10));
    }

    [Fact]
    public async Task Should_NormalizeAndSaveItem_When_SkuIsNew()
    {
        CatalogCreateResult created = await _store.TryAddAsync(" sku-900 ", " New Item ", 25.50m);

        Assert.False(created.IsDuplicateSku);
        Assert.Equal("SKU-900", created.Item!.Sku);
        Assert.Equal("New Item", created.Item.Name);

        await using OrderingDbContext otherContext = _database.CreateContext();
        Assert.Equal(created.Item, await new CatalogStore(otherContext).FindByIdAsync(created.Item.Id));
    }

    [Fact]
    public async Task Should_ReportConflictingSku_When_SkuDiffersOnlyByCaseOrSpaces()
    {
        CatalogCreateResult duplicate = await _store.TryAddAsync(" sku-100 ", "Another", 10m);

        Assert.True(duplicate.IsDuplicateSku);
        Assert.Equal("SKU-100", duplicate.ConflictingSku);
        Assert.Null(duplicate.Item);
    }

    [Theory]
    [InlineData(1, 7)]
    [InlineData(3, 3)]
    [InlineData(7, 1)]
    [InlineData(8, 1)]
    public async Task Should_ListEveryItemOnceInSkuOrder_When_FollowingCursors(int limit, int expectedPages)
    {
        foreach (string sku in new[] { "sku-250", "SKU-050", " sku-150 ", "SKU-999" })
            Assert.False((await _store.TryAddAsync(sku, "Item", 10m)).IsDuplicateSku);

        List<CatalogPage> pages = await ReadPagesAsync(limit);

        Assert.Equal(expectedPages, pages.Count);
        Assert.Equal(
            ["SKU-050", "SKU-100", "SKU-150", "SKU-200", "SKU-250", "SKU-300", "SKU-999"],
            pages.SelectMany(page => page.Items).Select(item => item.Sku));
    }

    [Fact]
    public async Task Should_NotRepeatOrSkipItems_When_ItemsAreAddedBetweenPages()
    {
        CatalogPage first = await _store.ListAsync(limit: 2);
        Assert.Equal(["SKU-100", "SKU-200"], first.Items.Select(item => item.Sku));

        await _store.TryAddAsync("SKU-050", "Before the cursor", 5m);
        await _store.TryAddAsync("SKU-250", "After the cursor", 25m);

        CatalogPage second = await _store.ListAsync(limit: 2, first.NextCursor);

        Assert.Equal(["SKU-250", "SKU-300"], second.Items.Select(item => item.Sku));
        Assert.Null(second.NextCursor);
    }

    [Fact]
    public async Task Should_ReturnEmptyPage_When_RemainingItemsWereDeleted()
    {
        CatalogPage first = await _store.ListAsync(limit: 2);
        await _db.CatalogItems.Where(item => item.Sku == "SKU-300").ExecuteDeleteAsync();

        CatalogPage last = await _store.ListAsync(limit: 2, first.NextCursor);

        Assert.Empty(last.Items);
        Assert.Null(last.NextCursor);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(CatalogStore.MaxPageLimit + 1)]
    public async Task Should_ThrowArgumentOutOfRangeException_When_LimitIsInvalid(int limit) =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _store.ListAsync(limit));

    public static TheoryData<string> InvalidCursors => new()
    {
        "",
        "   ",
        "not-a-valid-cursor!",
        "AA",
        Base64Url.EncodeToString([2, (byte)'S', (byte)'K', (byte)'U']), // unsupported version
        Base64Url.EncodeToString([1, 0xFF, 0xFE]), // invalid UTF-8
        Base64Url.EncodeToString([1, (byte)' ', (byte)'\t']), // blank SKU
        Base64Url.EncodeToString([1, .. Enumerable.Repeat((byte)'A', 600)]) // too long
    };

    [Theory]
    [MemberData(nameof(InvalidCursors))]
    public async Task Should_ThrowArgumentException_When_CursorIsInvalid(string cursor) =>
        await Assert.ThrowsAsync<ArgumentException>(() => _store.ListAsync(limit: 10, cursor));

    private async Task<string[]> ReadAllSkusAsync(int limit) =>
        (await ReadPagesAsync(limit)).SelectMany(page => page.Items).Select(item => item.Sku).ToArray();

    private async Task<List<CatalogPage>> ReadPagesAsync(int limit)
    {
        List<CatalogPage> pages = [];
        string? cursor = null;
        do
        {
            CatalogPage page = await _store.ListAsync(limit, cursor);
            pages.Add(page);
            Assert.InRange(pages.Count, 1, 100);
            cursor = page.NextCursor;
        } while (cursor is not null);

        return pages;
    }
}
