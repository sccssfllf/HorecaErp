using HoReCa.Contracts.Events;
using Xunit;

namespace HoReCa.UnitTests;

public class OrderEventSourcingTests
{
    [Fact]
    public void EventSourcing_RehydratesAccurateOrderState_FromEventStream()
    {
        // Arrange: Generate event history
        var orderId = Guid.NewGuid();
        var tableNumber = 5;
        var waiterId = "waiter-alex";
        var clientId = "tablet-01";
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-20);

        var burgerItem = new OrderItem(Guid.NewGuid(), "Craft Burger", 2, 220m, "KitchenHot");
        var burgerTag = Guid.NewGuid();

        var friesItem = new OrderItem(Guid.NewGuid(), "French Fries", 1, 80m, "KitchenHot");
        var friesTag = Guid.NewGuid();

        var lemonadeItem = new OrderItem(Guid.NewGuid(), "Berry Lemonade", 2, 65m, "Bar");
        var lemonadeTag = Guid.NewGuid();

        var events = new List<IOrderEvent>
        {
            new OrderCreatedEvent(orderId, tableNumber, waiterId, clientId, t0),
            new OrderItemAddedEvent(orderId, burgerTag, burgerItem, clientId, t0.AddMinutes(1)),
            new OrderItemAddedEvent(orderId, friesTag, friesItem, clientId, t0.AddMinutes(2)),
            new OrderItemAddedEvent(orderId, lemonadeTag, lemonadeItem, clientId, t0.AddMinutes(3)),
            // Customer cancelled fries before cooking
            new OrderItemRemovedEvent(orderId, friesTag, "Customer cancelled", clientId, t0.AddMinutes(4)),
            // Order sent to kitchen
            new OrderStatusChangedEvent(orderId, OrderStatus.Created, OrderStatus.InCooking, waiterId, t0.AddMinutes(5))
        };

        // Act: Fold events to rehydrate aggregate
        var aggregate = OrderAggregate.Fold(events);

        // Assert
        Assert.Equal(orderId, aggregate.Id);
        Assert.Equal(tableNumber, aggregate.TableNumber);
        Assert.Equal(waiterId, aggregate.WaiterId);
        Assert.Equal(OrderStatus.InCooking, aggregate.Status);

        // Visible items: 2 Burgers (440m) + 2 Lemonades (130m) = 570m (Fries removed)
        var visibleItems = aggregate.Items.GetVisibleElements();
        Assert.Equal(2, visibleItems.Count);
        Assert.False(aggregate.Items.ContainsTag(friesTag), "Fries must not be visible.");
        Assert.True(aggregate.Items.ContainsTag(burgerTag), "Burger must be visible.");
        Assert.True(aggregate.Items.ContainsTag(lemonadeTag), "Lemonade must be visible.");

        var expectedTotal = (2 * 220m) + (2 * 65m); // 440 + 130 = 570
        Assert.Equal(expectedTotal, aggregate.TotalAmount);
        Assert.Equal(6, aggregate.Version);
    }

    [Fact]
    public void BusinessInvariant_CannotMarkPaid_WhenPaymentIsIncomplete()
    {
        // Arrange
        var aggregate = OrderAggregate.Create(Guid.NewGuid(), 10, "waiter-1", "tablet-1");
        aggregate.AddItem(new OrderItem(Guid.NewGuid(), "Ribeye Steak", 1, 600m), "tablet-1");

        // Act: Pay only 400 UAH (200 UAH deficit)
        aggregate.RecordPayment(400m, "CreditCard", "TX-12345");

        // Assert: Status cannot be manually set to Paid
        var ex = Assert.Throws<InvalidOperationException>(() =>
        {
            aggregate.ChangeStatus(OrderStatus.Paid, "waiter-1");
        });

        Assert.Contains("less than total amount", ex.Message);
        Assert.NotEqual(OrderStatus.Paid, aggregate.Status);

        // Act: Pay the remaining 200 UAH
        aggregate.RecordPayment(200m, "Cash", "TX-12346");

        // Assert: Aggregate automatically marks as Paid once full sum is covered
        Assert.Equal(OrderStatus.Paid, aggregate.Status);
        Assert.Equal(600m, aggregate.PaidAmount);
    }

    [Fact]
    public void BusinessInvariant_CannotModifyItems_WhenInReadyStatus_WithoutManagerOverride()
    {
        // Arrange
        var aggregate = OrderAggregate.Create(Guid.NewGuid(), 3, "waiter-1", "tablet-1");
        var itemTag = aggregate.AddItem(new OrderItem(Guid.NewGuid(), "Caesar Salad", 1, 180m), "tablet-1");

        aggregate.ChangeStatus(OrderStatus.InCooking, "kitchen-hot");
        aggregate.ChangeStatus(OrderStatus.Ready, "kitchen-hot");

        // Act & Assert 1: Waiter tries to add an item while food is already Ready on pass
        var ex1 = Assert.Throws<InvalidOperationException>(() =>
        {
            aggregate.AddItem(new OrderItem(Guid.NewGuid(), "Espresso", 1, 45m), "tablet-1", isManager: false);
        });
        Assert.Contains("without manager permission", ex1.Message);

        // Act & Assert 2: Waiter tries to remove an item without manager override
        var ex2 = Assert.Throws<InvalidOperationException>(() =>
        {
            aggregate.RemoveItem(itemTag, "Mistake", "tablet-1", isManager: false);
        });
        Assert.Contains("without manager permission", ex2.Message);

        // Act & Assert 3: Manager uses override pin
        var newTag = aggregate.AddItem(new OrderItem(Guid.NewGuid(), "Special Cocktail", 1, 200m), "manager-pos", isManager: true);
        Assert.True(aggregate.Items.ContainsTag(newTag));
    }

    [Fact]
    public void RecordPayment_IsIdempotent_ForDuplicateTransactionId()
    {
        var aggregate = OrderAggregate.Create(Guid.NewGuid(), 4, "waiter-1", "tablet-1");
        aggregate.AddItem(new OrderItem(Guid.NewGuid(), "Pizza Margherita", 1, 220m, "Pizza", Modifiers: new[] { "Тонке тісто" }), "tablet-1");

        aggregate.RecordPayment(220m, "Card", "TX-SAME-001");
        aggregate.RecordPayment(220m, "Card", "TX-SAME-001");

        Assert.Equal(OrderStatus.Paid, aggregate.Status);
        Assert.Equal(220m, aggregate.PaidAmount);
    }
}
