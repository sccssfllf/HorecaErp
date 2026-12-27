using HoReCa.CrdtCore;

namespace HoReCa.Contracts.Events;

public class OrderAggregate
{
    public Guid Id { get; private set; }
    public int TableNumber { get; private set; }
    public string WaiterId { get; private set; } = string.Empty;
    public OrderStatus Status { get; private set; } = OrderStatus.Created;
    public ORSet<OrderItem> Items { get; } = new();
    public decimal PaidAmount { get; private set; }
    public int Version { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public decimal TotalAmount => Items.GetVisibleElements()
        .Sum(e => e.Value.UnitPrice * e.Value.Quantity);

    private readonly List<IOrderEvent> _uncommittedEvents = new();
    private readonly HashSet<string> _processedTransactionIds = new(StringComparer.Ordinal);
    public IReadOnlyList<IOrderEvent> UncommittedEvents => _uncommittedEvents.AsReadOnly();

    public OrderAggregate()
    {
    }

    public static OrderAggregate Create(Guid orderId, int tableNumber, string waiterId, string clientId)
    {
        var aggregate = new OrderAggregate();
        var evt = new OrderCreatedEvent(orderId, tableNumber, waiterId, clientId, DateTimeOffset.UtcNow);
        aggregate.Apply(evt);
        aggregate._uncommittedEvents.Add(evt);
        return aggregate;
    }

    public Guid AddItem(OrderItem item, string clientId, bool isManager = false)
    {
        EnsureCanModifyItems(isManager);

        var tag = Guid.NewGuid();
        var evt = new OrderItemAddedEvent(Id, tag, item, clientId, DateTimeOffset.UtcNow);
        Apply(evt);
        _uncommittedEvents.Add(evt);
        return tag;
    }

    public void RemoveItem(Guid tag, string reason, string clientId, bool isManager = false)
    {
        EnsureCanModifyItems(isManager);

        if (!Items.ContainsTag(tag))
        {
            throw new KeyNotFoundException($"Order item with tag '{tag}' does not exist or was already removed.");
        }

        var evt = new OrderItemRemovedEvent(Id, tag, reason, clientId, DateTimeOffset.UtcNow);
        Apply(evt);
        _uncommittedEvents.Add(evt);
    }

    public void ChangeStatus(OrderStatus newStatus, string changedBy)
    {
        if (Status == OrderStatus.Paid && newStatus != OrderStatus.Paid)
        {
            throw new InvalidOperationException("Cannot change status of an already paid order.");
        }

        if (newStatus == OrderStatus.Paid && PaidAmount < TotalAmount)
        {
            throw new InvalidOperationException($"Cannot mark order as Paid: paid amount ({PaidAmount:C}) is less than total amount ({TotalAmount:C}).");
        }

        var evt = new OrderStatusChangedEvent(Id, Status, newStatus, changedBy, DateTimeOffset.UtcNow);
        Apply(evt);
        _uncommittedEvents.Add(evt);
    }

    public void RecordPayment(decimal amount, string paymentMethod, string transactionId)
    {
        if (amount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "Payment amount must be greater than zero.");
        }

        // Idempotent guard across asynchronous NATS consumer and synchronous HTTP fallback
        if (Status == OrderStatus.Paid || (!string.IsNullOrWhiteSpace(transactionId) && _processedTransactionIds.Contains(transactionId)))
        {
            return;
        }

        var evt = new OrderPaidEvent(Id, amount, paymentMethod, transactionId, DateTimeOffset.UtcNow);
        Apply(evt);
        _uncommittedEvents.Add(evt);

        // If payment covers the total, automatically mark as Paid
        if (PaidAmount >= TotalAmount && Status != OrderStatus.Paid)
        {
            ChangeStatus(OrderStatus.Paid, "System:PaymentProcessor");
        }
    }

    public void MergeCrdt(ORSet<OrderItem> incomingCrdt, string clientId)
    {
        Items.Merge(incomingCrdt);
        UpdatedAt = DateTimeOffset.UtcNow;
        Version++;

        var evt = new OrderCrdtMergedEvent(Id, incomingCrdt.GetState(), clientId, DateTimeOffset.UtcNow);
        _uncommittedEvents.Add(evt);
    }

    public void ClearUncommittedEvents()
    {
        _uncommittedEvents.Clear();
    }

    private void EnsureCanModifyItems(bool isManager)
    {
        if (Status == OrderStatus.Paid || Status == OrderStatus.Cancelled)
        {
            throw new InvalidOperationException($"Cannot modify items when order status is {Status}.");
        }

        if ((Status == OrderStatus.Ready || Status == OrderStatus.Served) && !isManager)
        {
            throw new InvalidOperationException($"Cannot modify items in {Status} status without manager permission.");
        }
    }

    public void Apply(IOrderEvent @event)
    {
        switch (@event)
        {
            case OrderCreatedEvent created:
                Id = created.OrderId;
                TableNumber = created.TableNumber;
                WaiterId = created.WaiterId;
                Status = OrderStatus.Created;
                CreatedAt = created.Timestamp;
                UpdatedAt = created.Timestamp;
                break;

            case OrderItemAddedEvent added:
                Items.Add(added.Item, added.ClientId, added.Tag, added.Timestamp.ToUnixTimeMilliseconds());
                UpdatedAt = added.Timestamp;
                break;

            case OrderItemRemovedEvent removed:
                Items.Remove(removed.Tag);
                UpdatedAt = removed.Timestamp;
                break;

            case OrderStatusChangedEvent statusChanged:
                Status = statusChanged.NewStatus;
                UpdatedAt = statusChanged.Timestamp;
                break;

            case OrderPaidEvent paid:
                PaidAmount += paid.Amount;
                if (!string.IsNullOrWhiteSpace(paid.TransactionId))
                {
                    _processedTransactionIds.Add(paid.TransactionId);
                }
                UpdatedAt = paid.Timestamp;
                break;

            case OrderCrdtMergedEvent merged:
                Items.ApplyState(merged.CrdtState);
                UpdatedAt = merged.Timestamp;
                break;
        }

        Version++;
    }

    public static OrderAggregate Fold(IEnumerable<IOrderEvent> events)
    {
        var aggregate = new OrderAggregate();
        foreach (var evt in events)
        {
            aggregate.Apply(evt);
        }
        return aggregate;
    }

    public OrderSummaryDto ToSummaryDto()
    {
        return new OrderSummaryDto(
            OrderId: Id,
            TableNumber: TableNumber,
            WaiterId: WaiterId,
            Status: Status,
            TotalAmount: TotalAmount,
            PaidAmount: PaidAmount,
            VisibleItems: Items.GetVisibleElements(),
            CreatedAt: CreatedAt,
            UpdatedAt: UpdatedAt
        );
    }
}
