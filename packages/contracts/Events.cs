namespace HoReCa.Contracts.Events;

public record OrderItemDto(
    Guid DishId,
    string DishName,
    decimal Quantity,
    decimal UnitPrice
);

public record OrderPlacedEvent(
    Guid OrderId,
    int TableNumber,
    DateTimeOffset CreatedAt,
    IReadOnlyList<OrderItemDto> Items
);

public record StockThresholdReachedEvent(
    Guid StockItemId,
    string Sku,
    string Name,
    decimal CurrentQuantity,
    decimal MinimumThreshold,
    DateTimeOffset Timestamp
);
