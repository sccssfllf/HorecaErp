using System.Text.Json.Serialization;
using HoReCa.CrdtCore;

namespace HoReCa.Contracts.Events;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OrderStatus
{
    Created,
    InCooking,
    Ready,
    Served,
    Paid,
    Cancelled
}

public record OrderItem(
    Guid DishId,
    string DishName,
    decimal Quantity,
    decimal UnitPrice,
    string Station = "KitchenHot",
    string? Note = null,
    IReadOnlyList<string>? Modifiers = null
);

public interface IOrderEvent
{
    Guid OrderId { get; }
    DateTimeOffset Timestamp { get; }
    string EventType => GetType().Name;
}

public record OrderCreatedEvent(
    Guid OrderId,
    int TableNumber,
    string WaiterId,
    string ClientId,
    DateTimeOffset Timestamp
) : IOrderEvent;

public record OrderItemAddedEvent(
    Guid OrderId,
    Guid Tag,
    OrderItem Item,
    string ClientId,
    DateTimeOffset Timestamp
) : IOrderEvent;

public record OrderItemRemovedEvent(
    Guid OrderId,
    Guid Tag,
    string Reason,
    string ClientId,
    DateTimeOffset Timestamp
) : IOrderEvent;

public record OrderStatusChangedEvent(
    Guid OrderId,
    OrderStatus OldStatus,
    OrderStatus NewStatus,
    string ChangedBy,
    DateTimeOffset Timestamp
) : IOrderEvent;

public record OrderPaidEvent(
    Guid OrderId,
    decimal Amount,
    string PaymentMethod,
    string TransactionId,
    DateTimeOffset Timestamp
) : IOrderEvent;

public record OrderCrdtMergedEvent(
    Guid OrderId,
    ORSetState<OrderItem> CrdtState,
    string ClientId,
    DateTimeOffset Timestamp
) : IOrderEvent;

public record OrderSummaryDto(
    Guid OrderId,
    int TableNumber,
    string WaiterId,
    OrderStatus Status,
    decimal TotalAmount,
    decimal PaidAmount,
    IReadOnlyList<ORSetElement<OrderItem>> VisibleItems,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt
);
