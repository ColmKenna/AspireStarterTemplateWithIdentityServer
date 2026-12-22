using System.Buffers.Binary;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Orders;

/// <summary>
///     Order projection returned by the Orders feature.
/// </summary>
public sealed record OrderSummary(
    Guid Id,
    string CustomerSubjectId,
    Guid CatalogItemId,
    string ItemName,
    int Quantity,
    decimal UnitPrice,
    decimal TotalPrice,
    DateTimeOffset CreatedAtUtc);

/// <summary>
///     A single bounded page of orders along with an optional opaque cursor for the next page.
/// </summary>
public sealed record OrderPage(IReadOnlyList<OrderSummary> Items, string? NextCursor);

/// <summary>
///     Creates orders and lists them newest first.
/// </summary>
internal sealed class OrderStore(OrderingDbContext db, TimeProvider timeProvider)
{
    public const int DefaultPageLimit = CursorPagination.DefaultPageLimit;
    public const int MaxPageLimit = CursorPagination.MaxPageLimit;

    private const int CursorPayloadLength = sizeof(long) + sizeof(long);
    private const int CursorByteLength = 1 + CursorPayloadLength;

    private static readonly Expression<Func<Order, OrderSummary>> ToSummary = order => new OrderSummary(
        order.Id,
        order.CustomerSubjectId,
        order.CatalogItemId,
        order.ItemName,
        order.Quantity,
        order.UnitPrice,
        order.TotalPrice,
        order.CreatedAtUtc);

    private static readonly Func<Order, OrderSummary> MapToSummary = ToSummary.Compile();

    public async Task<OrderPage> ListForUserAsync(
        string subjectId,
        bool includeAll,
        int? limit = null,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        int effectiveLimit = CursorPagination.ResolveLimit(limit);

        IQueryable<Order> query = db.Orders.AsNoTracking();
        if (!includeAll)
            query = query.Where(order => order.CustomerSubjectId == subjectId);

        if (cursor is not null)
        {
            if (!TryParseCursor(cursor, out OrderCursor position))
                throw new ArgumentException("Cursor is invalid.", nameof(cursor));

            var createdAtUtc = new DateTimeOffset(position.CreatedAtUtcTicks, TimeSpan.Zero);
            query = query.Where(order =>
                order.CreatedAtUtc < createdAtUtc ||
                (order.CreatedAtUtc == createdAtUtc && order.Sequence < position.Sequence));
        }

        // Every column is shown except the sequence, which the cursor needs, so whole rows are read.
        // One extra row shows whether another page follows, without a separate count.
        List<Order> orders = await query
            .OrderByDescending(order => order.CreatedAtUtc)
            .ThenByDescending(order => order.Sequence)
            .Take(effectiveLimit + 1)
            .ToListAsync(cancellationToken);

        bool hasMore = CursorPagination.TrimLookahead(orders, effectiveLimit);
        return new OrderPage(
            orders.ConvertAll(order => MapToSummary(order)),
            hasMore ? EncodeCursor(orders[^1]) : null);
    }

    public Task<OrderSummary?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Orders.AsNoTracking()
            .Where(order => order.Id == id)
            .Select(ToSummary)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<OrderSummary> CreateAsync(
        string subjectId,
        Guid catalogItemId,
        string itemName,
        int quantity,
        decimal unitPrice,
        CancellationToken cancellationToken = default)
    {
        var order = new Order
        {
            Id = Guid.CreateVersion7(),
            CustomerSubjectId = subjectId,
            CatalogItemId = catalogItemId,
            ItemName = itemName,
            Quantity = quantity,
            UnitPrice = unitPrice,
            TotalPrice = unitPrice * quantity,
            CreatedAtUtc = timeProvider.GetUtcNow()
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync(cancellationToken);

        return MapToSummary(order);
    }

    internal static bool TryParseCursor(string? cursor, out OrderCursor parsed)
    {
        parsed = default;
        Span<byte> buffer = stackalloc byte[CursorByteLength];
        if (!CursorPagination.TryDecodeVersionedPayload(cursor, buffer, minPayloadLength: CursorPayloadLength, out ReadOnlySpan<byte> payload))
            return false;

        long ticks = BinaryPrimitives.ReadInt64LittleEndian(payload.Slice(0, sizeof(long)));
        long sequence = BinaryPrimitives.ReadInt64LittleEndian(payload.Slice(sizeof(long), sizeof(long)));

        if ((ulong)ticks > (ulong)DateTimeOffset.MaxValue.UtcTicks || sequence < 1)
            return false;

        parsed = new OrderCursor(ticks, sequence);
        return true;
    }

    private static string EncodeCursor(Order order) =>
        CursorPagination.EncodeVersionedPayload(
            CursorPayloadLength,
            order,
            static (payload, value) =>
            {
                BinaryPrimitives.WriteInt64LittleEndian(payload.Slice(0, sizeof(long)), value.CreatedAtUtc.UtcTicks);
                BinaryPrimitives.WriteInt64LittleEndian(payload.Slice(sizeof(long), sizeof(long)), value.Sequence);
            });

    internal readonly record struct OrderCursor(long CreatedAtUtcTicks, long Sequence);
}
