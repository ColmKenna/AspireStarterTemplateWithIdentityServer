using System.Buffers.Binary;
using System.Buffers.Text;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Orders;

namespace Sales.Api.UnitTests;

public sealed class OrderStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset StartTime = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private readonly AdjustableTimeProvider _time = new() { UtcNow = StartTime };
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private OrderStore _store = null!;

    public async Task InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _store = new OrderStore(_db, _time);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_SaveTotalAndCreationTime_When_OrderIsCreated()
    {
        OrderSummary created = await _store.CreateAsync("alice", SampleCatalog.StarterPackId, "Starter", 2, 49.00m);

        Assert.Equal(98.00m, created.TotalPrice);
        Assert.Equal(StartTime, created.CreatedAtUtc);

        await using OrderingDbContext otherContext = _database.CreateContext();
        Assert.Equal(created, await new OrderStore(otherContext, _time).FindByIdAsync(created.Id));
    }

    [Fact]
    public async Task Should_ReturnNull_When_OrderIsUnknown() =>
        Assert.Null(await _store.FindByIdAsync(Guid.NewGuid()));

    [Fact]
    public async Task Should_ListOnlyOwnOrders_When_IncludeAllIsFalse()
    {
        OrderSummary first = await CreateAsync("alice", minute: 0);
        OrderSummary second = await CreateAsync("bob", minute: 5);
        OrderSummary third = await CreateAsync("alice", minute: 10);

        Assert.Equal([third.Id, first.Id], await ReadAllAsync("alice", includeAll: false, limit: 10));
        Assert.Equal([third.Id, second.Id, first.Id], await ReadAllAsync("admin", includeAll: true, limit: 10));
        Assert.Empty(await ReadAllAsync("charlie", includeAll: false, limit: 10));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task Should_ListNewestFirstWithoutGaps_When_OrdersShareACreationTime(int limit)
    {
        OrderSummary t10 = await CreateAsync("alice", minute: 10);
        OrderSummary t20 = await CreateAsync("bob", minute: 20);
        OrderSummary t5 = await CreateAsync("alice", minute: 5);
        OrderSummary t15First = await CreateAsync("alice", minute: 15);
        OrderSummary t15Second = await CreateAsync("alice", minute: 15);

        Assert.Equal([t15Second.Id, t15First.Id, t10.Id, t5.Id], await ReadAllAsync("alice", includeAll: false, limit));
        Assert.Equal([t20.Id, t15Second.Id, t15First.Id, t10.Id, t5.Id], await ReadAllAsync("admin", includeAll: true, limit));
    }

    [Fact]
    public async Task Should_KeepNextPageStable_When_NewerOrderArrives()
    {
        OrderSummary oldest = await CreateAsync("alice", minute: 0);
        OrderSummary middle = await CreateAsync("alice", minute: 1);
        OrderSummary newest = await CreateAsync("alice", minute: 2);
        OrderPage first = await _store.ListForUserAsync("alice", includeAll: false, limit: 1);
        await CreateAsync("alice", minute: 3);

        OrderPage second = await _store.ListForUserAsync("alice", includeAll: false, limit: 2, first.NextCursor);

        Assert.Equal(newest.Id, Assert.Single(first.Items).Id);
        Assert.Equal([middle.Id, oldest.Id], second.Items.Select(order => order.Id));
        Assert.Null(second.NextCursor);
    }

    [Fact]
    public async Task Should_NotExposeOtherCustomers_When_CursorCameFromAdminList()
    {
        await CreateAsync("alice", minute: 0);
        await CreateAsync("bob", minute: 1);
        OrderPage admin = await _store.ListForUserAsync("admin", includeAll: true, limit: 1);

        OrderPage bob = await _store.ListForUserAsync("bob", includeAll: false, limit: 1, admin.NextCursor);

        Assert.Empty(bob.Items);
        Assert.Null(bob.NextCursor);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(OrderStore.MaxPageLimit + 1)]
    public async Task Should_ThrowArgumentOutOfRangeException_When_LimitIsInvalid(int limit) =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => _store.ListForUserAsync("alice", includeAll: false, limit));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-valid-cursor")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Should_ThrowArgumentException_When_CursorIsInvalid(string cursor) =>
        await Assert.ThrowsAsync<ArgumentException>(
            () => _store.ListForUserAsync("alice", includeAll: false, limit: 10, cursor));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 1)]
    [InlineData(long.MaxValue, 1)]
    public async Task Should_ThrowArgumentException_When_CursorPositionIsImpossible(long ticks, long sequence)
    {
        byte[] bytes = new byte[17];
        bytes[0] = 1;
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(1), ticks);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(9), sequence);

        await Assert.ThrowsAsync<ArgumentException>(
            () => _store.ListForUserAsync("alice", includeAll: false, limit: 2, Base64Url.EncodeToString(bytes)));
    }

    private Task<OrderSummary> CreateAsync(string customer, int minute)
    {
        _time.UtcNow = StartTime.AddMinutes(minute);
        return _store.CreateAsync(customer, SampleCatalog.StarterPackId, "Starter", 1, 10m);
    }

    private async Task<Guid[]> ReadAllAsync(string subjectId, bool includeAll, int limit)
    {
        List<Guid> ids = [];
        string? cursor = null;
        do
        {
            OrderPage page = await _store.ListForUserAsync(subjectId, includeAll, limit, cursor);
            ids.AddRange(page.Items.Select(order => order.Id));
            Assert.InRange(ids.Count, 0, 100);
            cursor = page.NextCursor;
        } while (cursor is not null);

        return [.. ids];
    }

    /// <summary>A clock that a test can move in either direction.</summary>
    private sealed class AdjustableTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
