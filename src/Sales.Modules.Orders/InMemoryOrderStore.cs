using System.Collections.Concurrent;

namespace Sales.Modules.Orders;

/// <summary>
///     Order projection returned by the Orders module.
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
///     Thread-safe in-memory store for orders, using an injected <see cref="TimeProvider" />
///     so timestamps are deterministic in tests.
/// </summary>
internal sealed class InMemoryOrderStore(TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<Guid, OrderSummary> _orders = new();

    public IReadOnlyList<OrderSummary> ListForUser(string subjectId, bool includeAll)
    {
        IEnumerable<OrderSummary> query = includeAll
            ? _orders.Values
            : _orders.Values.Where(order => string.Equals(order.CustomerSubjectId, subjectId, StringComparison.Ordinal));

        return query.OrderByDescending(order => order.CreatedAtUtc).ToArray();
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

        _orders[order.Id] = order;
        return order;
    }
}
