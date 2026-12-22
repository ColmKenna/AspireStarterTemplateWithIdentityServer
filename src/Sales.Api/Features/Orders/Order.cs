namespace Sales.Api.Features.Orders;

internal sealed class Order
{
    public const int MaxSubjectIdLength = 200;

    public long Sequence { get; init; }
    public Guid Id { get; init; }
    public required string CustomerSubjectId { get; init; }
    public Guid CatalogItemId { get; init; }
    public required string ItemName { get; init; }
    public int Quantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal TotalPrice { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}
