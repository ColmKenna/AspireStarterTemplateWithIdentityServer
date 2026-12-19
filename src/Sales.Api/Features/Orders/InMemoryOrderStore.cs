using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Collections.Concurrent;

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
///     Thread-safe in-memory store for orders, using an injected <see cref="TimeProvider" />
///     so timestamps are deterministic in tests.
/// </summary>
internal sealed class InMemoryOrderStore(TimeProvider timeProvider)
{
    public const int DefaultPageLimit = 50;
    public const int MaxPageLimit = 200;

    private const byte CursorVersion = 1;
    private const int CursorByteLength = 1 + sizeof(long) + sizeof(long);

    private readonly ConcurrentDictionary<Guid, OrderSummary> _orders = new();
    private readonly ConcurrentDictionary<string, OrderedOrderList> _ordersByCustomer = new(StringComparer.Ordinal);
    private readonly OrderedOrderList _allOrders = new();
    private long _nextSequence;

    public IReadOnlyList<OrderSummary> ListForUser(string subjectId, bool includeAll)
    {
        OrderedOrderList? index = ResolveIndex(subjectId, includeAll);
        return index is null ? [] : index.GetAllDescending();
    }

    public OrderPage ListForUser(string subjectId, bool includeAll, int? limit = null, string? cursor = null)
    {
        int effectiveLimit = limit ?? DefaultPageLimit;
        if (effectiveLimit is < 1 or > MaxPageLimit)
            throw new ArgumentOutOfRangeException(
                nameof(limit),
                effectiveLimit,
                $"Limit must be between 1 and {MaxPageLimit}.");

        OrderCursor? parsedCursor = null;
        if (cursor is not null)
        {
            if (!TryParseCursor(cursor, out OrderCursor decoded))
                throw new ArgumentException("Cursor is invalid.", nameof(cursor));

            parsedCursor = decoded;
        }

        OrderedOrderList? index = ResolveIndex(subjectId, includeAll);
        if (index is null)
            return new OrderPage([], null);

        return index.GetPage(effectiveLimit, parsedCursor);
    }

    public OrderSummary? FindById(Guid id) =>
        _orders.TryGetValue(id, out OrderSummary? order) ? order : null;

    public OrderSummary Create(string subjectId, Guid catalogItemId, string itemName, int quantity, decimal unitPrice)
    {
        var order = new OrderSummary(
            Id: Guid.NewGuid(),
            CustomerSubjectId: subjectId,
            CatalogItemId: catalogItemId,
            ItemName: itemName,
            Quantity: quantity,
            UnitPrice: unitPrice,
            TotalPrice: unitPrice * quantity,
            CreatedAtUtc: timeProvider.GetUtcNow());

        long sequence = Interlocked.Increment(ref _nextSequence);
        var indexed = new IndexedOrder(order, sequence);

        _orders[order.Id] = order;

        OrderedOrderList customerIndex = _ordersByCustomer.GetOrAdd(subjectId, static _ => new OrderedOrderList());
        customerIndex.Add(indexed);
        _allOrders.Add(indexed);

        return order;
    }

    internal static bool TryParseCursor(string? cursor, out OrderCursor parsed)
    {
        parsed = default;
        if (string.IsNullOrEmpty(cursor))
            return false;

        Span<byte> buffer = stackalloc byte[CursorByteLength];
        if (Base64Url.DecodeFromChars(cursor.AsSpan(), buffer, out int charsConsumed, out int bytesWritten) != OperationStatus.Done ||
            charsConsumed != cursor.Length ||
            bytesWritten != CursorByteLength)
            return false;

        if (buffer[0] != CursorVersion)
            return false;

        long ticks = BinaryPrimitives.ReadInt64LittleEndian(buffer.Slice(1, sizeof(long)));
        long sequence = BinaryPrimitives.ReadInt64LittleEndian(buffer.Slice(1 + sizeof(long), sizeof(long)));

        if (ticks < DateTimeOffset.MinValue.UtcTicks ||
            ticks > DateTimeOffset.MaxValue.UtcTicks ||
            sequence < 1)
            return false;

        parsed = new OrderCursor(ticks, sequence);
        return true;
    }

    private static string EncodeCursor(IndexedOrder entry)
    {
        Span<byte> buffer = stackalloc byte[CursorByteLength];
        buffer[0] = CursorVersion;
        BinaryPrimitives.WriteInt64LittleEndian(buffer.Slice(1, sizeof(long)), entry.Order.CreatedAtUtc.UtcTicks);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.Slice(1 + sizeof(long), sizeof(long)), entry.Sequence);
        return Base64Url.EncodeToString(buffer);
    }

    private OrderedOrderList? ResolveIndex(string subjectId, bool includeAll)
    {
        if (includeAll)
            return _allOrders;

        return _ordersByCustomer.TryGetValue(subjectId, out OrderedOrderList? customerIndex)
            ? customerIndex
            : null;
    }

    internal readonly record struct OrderCursor(long CreatedAtUtcTicks, long Sequence);

    private readonly record struct IndexedOrder(OrderSummary Order, long Sequence)
    {
        public int CompareAscendingTo(IndexedOrder other)
        {
            int timeComparison = Order.CreatedAtUtc.UtcTicks.CompareTo(other.Order.CreatedAtUtc.UtcTicks);
            return timeComparison != 0 ? timeComparison : Sequence.CompareTo(other.Sequence);
        }

        public int CompareAscendingTo(OrderCursor cursor)
        {
            int timeComparison = Order.CreatedAtUtc.UtcTicks.CompareTo(cursor.CreatedAtUtcTicks);
            return timeComparison != 0 ? timeComparison : Sequence.CompareTo(cursor.Sequence);
        }
    }

    /// <summary>
    ///     Maintains orders in ascending <c>(CreatedAtUtc.UtcTicks, Sequence)</c> order so monotonic
    ///     appends run in O(1) amortized time and descending reads slice from the tail in O(limit).
    /// </summary>
    private sealed class OrderedOrderList
    {
        private readonly Lock _lock = new();
        private readonly List<IndexedOrder> _entries = [];

        public void Add(IndexedOrder entry)
        {
            lock (_lock)
            {
                if (_entries.Count == 0 || _entries[^1].CompareAscendingTo(entry) <= 0)
                {
                    _entries.Add(entry);
                    return;
                }

                int insertIndex = FindInsertIndex(entry);
                _entries.Insert(insertIndex, entry);
            }
        }

        public OrderSummary[] GetAllDescending()
        {
            lock (_lock)
            {
                int count = _entries.Count;
                if (count == 0)
                    return [];

                var result = new OrderSummary[count];
                for (int i = 0; i < count; i++)
                    result[i] = _entries[count - 1 - i].Order;

                return result;
            }
        }

        public OrderPage GetPage(int limit, OrderCursor? cursor)
        {
            lock (_lock)
            {
                int startIndex = cursor.HasValue
                    ? FindLastIndexStrictlyBefore(cursor.Value)
                    : _entries.Count - 1;

                if (startIndex < 0)
                    return new OrderPage([], null);

                int take = Math.Min(limit, startIndex + 1);
                var items = new OrderSummary[take];
                for (int i = 0; i < take; i++)
                    items[i] = _entries[startIndex - i].Order;

                int lastReturnedIndex = startIndex - take + 1;
                string? nextCursor = lastReturnedIndex > 0
                    ? EncodeCursor(_entries[lastReturnedIndex])
                    : null;

                return new OrderPage(items, nextCursor);
            }
        }

        private int FindInsertIndex(IndexedOrder entry)
        {
            int low = 0;
            int high = _entries.Count;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (_entries[mid].CompareAscendingTo(entry) <= 0)
                    low = mid + 1;
                else
                    high = mid;
            }

            return low;
        }

        private int FindLastIndexStrictlyBefore(OrderCursor cursor)
        {
            int low = 0;
            int high = _entries.Count;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (_entries[mid].CompareAscendingTo(cursor) < 0)
                    low = mid + 1;
                else
                    high = mid;
            }

            return low - 1;
        }
    }
}
