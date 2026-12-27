using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using NATS.Client.Core;
using HoReCa.Contracts.Events;
using HoReCa.CrdtCore;
using HoReCa.OrderService.Data;
using HoReCa.OrderService.Hubs;

namespace HoReCa.OrderService.Services;

public record CreateOrderRequest(
    int TableNumber,
    string WaiterId,
    string ClientId,
    Guid? CustomOrderId = null,
    List<OrderItem>? InitialItems = null
);

public record AddItemRequest(
    OrderItem Item,
    string ClientId,
    bool IsManager = false
);

public record RemoveItemRequest(
    string Reason,
    string ClientId,
    bool IsManager = false
);

public record ChangeStatusRequest(
    OrderStatus NewStatus,
    string ChangedBy
);

public record RecordPaymentRequest(
    decimal Amount,
    string PaymentMethod,
    string TransactionId
);

public interface IOrderService
{
    Task<OrderAggregate> CreateOrderAsync(CreateOrderRequest req, CancellationToken ct = default);
    Task<OrderAggregate?> GetOrderAsync(Guid orderId, CancellationToken ct = default);
    Task<IReadOnlyList<OrderSummaryDto>> GetActiveOrdersAsync(CancellationToken ct = default);
    Task<OrderAggregate> AddItemAsync(Guid orderId, AddItemRequest req, CancellationToken ct = default);
    Task<OrderAggregate> RemoveItemAsync(Guid orderId, Guid tag, RemoveItemRequest req, CancellationToken ct = default);
    Task<OrderAggregate> ChangeStatusAsync(Guid orderId, ChangeStatusRequest req, CancellationToken ct = default);
    Task<OrderAggregate> RecordPaymentAsync(Guid orderId, RecordPaymentRequest req, CancellationToken ct = default);
    Task<OrderAggregate> SyncCrdtAsync(
        Guid orderId,
        ORSetState<OrderItem> crdtState,
        string clientId,
        int? tableNumber = null,
        string? waiterId = null,
        OrderStatus? targetStatus = null,
        CancellationToken ct = default);
}

public class OrderService : IOrderService
{
    private readonly OrderDbContext _context;
    private readonly IHubContext<OrderHub, IOrderHubClient> _hubContext;
    private readonly IConfiguration _configuration;
    private readonly ILogger<OrderService> _logger;

    public OrderService(
        OrderDbContext context,
        IHubContext<OrderHub, IOrderHubClient> hubContext,
        IConfiguration configuration,
        ILogger<OrderService> logger)
    {
        _context = context;
        _hubContext = hubContext;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<OrderAggregate> CreateOrderAsync(CreateOrderRequest req, CancellationToken ct = default)
    {
        var orderId = req.CustomOrderId ?? Guid.NewGuid();
        var aggregate = OrderAggregate.Create(orderId, req.TableNumber, req.WaiterId, req.ClientId);

        if (req.InitialItems != null && req.InitialItems.Count > 0)
        {
            foreach (var item in req.InitialItems)
            {
                aggregate.AddItem(item, req.ClientId);
            }
        }

        await PersistAndPublishAsync(aggregate, isNew: true, ct);
        return aggregate;
    }

    public async Task<OrderAggregate?> GetOrderAsync(Guid orderId, CancellationToken ct = default)
    {
        var eventEntities = await _context.OrderEvents
            .Where(e => e.OrderId == orderId)
            .OrderBy(e => e.Version)
            .ToListAsync(ct);

        if (eventEntities.Count == 0)
        {
            return null;
        }

        var events = eventEntities.Select(DeserializeEvent).ToList();
        return OrderAggregate.Fold(events);
    }

    public async Task<IReadOnlyList<OrderSummaryDto>> GetActiveOrdersAsync(CancellationToken ct = default)
    {
        var snapshots = await _context.OrderSnapshots
            .Where(s => s.Status != OrderStatus.Paid && s.Status != OrderStatus.Cancelled)
            .OrderByDescending(s => s.UpdatedAt)
            .ToListAsync(ct);

        var list = new List<OrderSummaryDto>();
        foreach (var s in snapshots)
        {
            var visibleItems = JsonSerializer.Deserialize<List<ORSetElement<OrderItem>>>(s.ItemsJson)
                ?? new List<ORSetElement<OrderItem>>();

            list.Add(new OrderSummaryDto(
                OrderId: s.OrderId,
                TableNumber: s.TableNumber,
                WaiterId: s.WaiterId,
                Status: s.Status,
                TotalAmount: s.TotalAmount,
                PaidAmount: s.PaidAmount,
                VisibleItems: visibleItems,
                CreatedAt: s.CreatedAt,
                UpdatedAt: s.UpdatedAt
            ));
        }

        return list;
    }

    public async Task<OrderAggregate> AddItemAsync(Guid orderId, AddItemRequest req, CancellationToken ct = default)
    {
        var aggregate = await GetOrderAsync(orderId, ct)
            ?? throw new KeyNotFoundException($"Order '{orderId}' not found.");

        aggregate.AddItem(req.Item, req.ClientId, req.IsManager);
        await PersistAndPublishAsync(aggregate, isNew: false, ct);
        return aggregate;
    }

    public async Task<OrderAggregate> RemoveItemAsync(Guid orderId, Guid tag, RemoveItemRequest req, CancellationToken ct = default)
    {
        var aggregate = await GetOrderAsync(orderId, ct)
            ?? throw new KeyNotFoundException($"Order '{orderId}' not found.");

        aggregate.RemoveItem(tag, req.Reason, req.ClientId, req.IsManager);
        await PersistAndPublishAsync(aggregate, isNew: false, ct);
        return aggregate;
    }

    public async Task<OrderAggregate> ChangeStatusAsync(Guid orderId, ChangeStatusRequest req, CancellationToken ct = default)
    {
        var aggregate = await GetOrderAsync(orderId, ct)
            ?? throw new KeyNotFoundException($"Order '{orderId}' not found.");

        aggregate.ChangeStatus(req.NewStatus, req.ChangedBy);
        await PersistAndPublishAsync(aggregate, isNew: false, ct);
        return aggregate;
    }

    public async Task<OrderAggregate> RecordPaymentAsync(Guid orderId, RecordPaymentRequest req, CancellationToken ct = default)
    {
        var aggregate = await GetOrderAsync(orderId, ct)
            ?? throw new KeyNotFoundException($"Order '{orderId}' not found.");

        aggregate.RecordPayment(req.Amount, req.PaymentMethod, req.TransactionId);
        await PersistAndPublishAsync(aggregate, isNew: false, ct);
        return aggregate;
    }

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _syncLocks = new();

    public async Task<OrderAggregate> SyncCrdtAsync(
        Guid orderId,
        ORSetState<OrderItem> crdtState,
        string clientId,
        int? tableNumber = null,
        string? waiterId = null,
        OrderStatus? targetStatus = null,
        CancellationToken ct = default)
    {
        var lockKey = tableNumber is > 0 ? $"table:{tableNumber.Value}" : $"order:{orderId}";
        var syncLock = _syncLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        await syncLock.WaitAsync(ct);

        try
        {
            var aggregate = await GetOrderAsync(orderId, ct);
            var isNew = false;

            // If two tablets opened the same free table while offline, merge into the active table order
            if (aggregate == null && tableNumber is > 0)
            {
                var activeTableOrderId = await _context.OrderSnapshots
                    .Where(s => s.TableNumber == tableNumber.Value
                        && s.Status != OrderStatus.Paid
                        && s.Status != OrderStatus.Cancelled)
                    .OrderByDescending(s => s.UpdatedAt)
                    .Select(s => (Guid?)s.OrderId)
                    .FirstOrDefaultAsync(ct);

                if (activeTableOrderId.HasValue)
                {
                    aggregate = await GetOrderAsync(activeTableOrderId.Value, ct);
                }
            }

            if (aggregate == null)
            {
                aggregate = OrderAggregate.Create(
                    orderId,
                    tableNumber: tableNumber is > 0 ? tableNumber.Value : 1,
                    waiterId: string.IsNullOrWhiteSpace(waiterId) ? "Олександр К." : waiterId,
                    clientId: clientId);
                isNew = true;
            }

            var prevVisibleTags = aggregate.Items.GetVisibleElements()
                .Select(e => e.Tag)
                .ToHashSet();

            var incomingCrdt = new ORSet<OrderItem>(crdtState);
            var mergedProbe = aggregate.Items.Clone();
            mergedProbe.Merge(incomingCrdt);

            if (!aggregate.Items.StateEquals(mergedProbe))
            {
                aggregate.MergeCrdt(incomingCrdt, clientId);
            }

            // If new dishes were added to an already Ready/Served order, return it to Created so KDS shows it again
            var hasNewVisibleItems = aggregate.Items.GetVisibleElements()
                .Any(e => !prevVisibleTags.Contains(e.Tag));

            if (hasNewVisibleItems && (aggregate.Status == OrderStatus.Ready || aggregate.Status == OrderStatus.Served))
            {
                aggregate.ChangeStatus(OrderStatus.Created, waiterId ?? clientId);
            }
            else if (targetStatus.HasValue &&
                targetStatus.Value != OrderStatus.Paid &&
                (int)targetStatus.Value > (int)aggregate.Status)
            {
                aggregate.ChangeStatus(targetStatus.Value, waiterId ?? clientId);
            }

            await PersistAndPublishAsync(aggregate, isNew: isNew, ct);
            return aggregate;
        }
        finally
        {
            syncLock.Release();
        }
    }

    private async Task PersistAndPublishAsync(OrderAggregate aggregate, bool isNew, CancellationToken ct)
    {
        var uncommitted = aggregate.UncommittedEvents.ToList();
        if (uncommitted.Count == 0)
        {
            return;
        }

        // Get max current version in DB
        var currentMaxVersion = await _context.OrderEvents
            .Where(e => e.OrderId == aggregate.Id)
            .MaxAsync(e => (int?)e.Version, ct) ?? 0;

        foreach (var evt in uncommitted)
        {
            currentMaxVersion++;
            var entity = new OrderEventEntity
            {
                OrderId = aggregate.Id,
                Version = currentMaxVersion,
                EventType = evt.EventType,
                Payload = JsonSerializer.Serialize(evt, evt.GetType()),
                Timestamp = evt.Timestamp
            };
            _context.OrderEvents.Add(entity);
        }

        // Update Snapshot
        var snapshot = await _context.OrderSnapshots.FindAsync(new object[] { aggregate.Id }, ct);
        var visibleItems = aggregate.Items.GetVisibleElements();
        var itemsJson = JsonSerializer.Serialize(visibleItems);

        if (snapshot == null)
        {
            snapshot = new OrderSnapshotEntity
            {
                OrderId = aggregate.Id,
                TableNumber = aggregate.TableNumber,
                WaiterId = aggregate.WaiterId,
                Status = aggregate.Status,
                TotalAmount = aggregate.TotalAmount,
                PaidAmount = aggregate.PaidAmount,
                ItemsJson = itemsJson,
                CreatedAt = aggregate.CreatedAt,
                UpdatedAt = aggregate.UpdatedAt
            };
            _context.OrderSnapshots.Add(snapshot);
        }
        else
        {
            snapshot.Status = aggregate.Status;
            snapshot.TotalAmount = aggregate.TotalAmount;
            snapshot.PaidAmount = aggregate.PaidAmount;
            snapshot.ItemsJson = itemsJson;
            snapshot.UpdatedAt = aggregate.UpdatedAt;
        }

        await _context.SaveChangesAsync(ct);
        aggregate.ClearUncommittedEvents();

        // Broadcast to SignalR KDS and Waiters
        var summaryDto = aggregate.ToSummaryDto();
        try
        {
            if (isNew)
            {
                await _hubContext.Clients.All.OrderCreated(summaryDto);
            }
            else
            {
                await _hubContext.Clients.All.OrderUpdated(summaryDto);
            }

            // Also notify stations for visible items
            var distinctStations = visibleItems.Select(i => i.Value.Station.ToLowerInvariant()).Distinct();
            foreach (var station in distinctStations)
            {
                await _hubContext.Clients.Group($"station_{station}").OrderStatusChanged(aggregate.Id, aggregate.Status, station);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("SignalR broadcasting error: {Message}", ex.Message);
        }

        // Publish to NATS for Inventory Service FIFO deduction when order is placed
        if (isNew || uncommitted.Any(e => e is OrderItemAddedEvent or OrderCrdtMergedEvent))
        {
            await PublishOrderPlacedToNatsAsync(aggregate, ct);
        }
    }

    private static readonly SemaphoreSlim _natsInitLock = new(1, 1);
    private static NatsConnection? _sharedNats;

    private async ValueTask<NatsConnection> GetSharedNatsAsync(string natsUrl, CancellationToken ct)
    {
        if (_sharedNats != null && _sharedNats.ConnectionState == NatsConnectionState.Open)
        {
            return _sharedNats;
        }

        await _natsInitLock.WaitAsync(ct);
        try
        {
            if (_sharedNats != null && _sharedNats.ConnectionState == NatsConnectionState.Open)
            {
                return _sharedNats;
            }

            var opts = new NatsOpts { Url = natsUrl };
            var conn = new NatsConnection(opts);
            await conn.ConnectAsync();
            _sharedNats = conn;
            return _sharedNats;
        }
        finally
        {
            _natsInitLock.Release();
        }
    }

    private async Task PublishOrderPlacedToNatsAsync(OrderAggregate aggregate, CancellationToken ct)
    {
        var natsUrl = _configuration.GetValue<string>("NATS_URL") ?? "nats://localhost:4222";
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1500));

            var nats = await GetSharedNatsAsync(natsUrl, timeoutCts.Token);

            var visibleItems = aggregate.Items.GetVisibleElements();
            var orderItemDtos = visibleItems.Select(v => new OrderItemDto(
                DishId: v.Value.DishId,
                DishName: v.Value.DishName,
                Quantity: v.Value.Quantity,
                UnitPrice: v.Value.UnitPrice
            )).ToList();

            var orderPlacedEvent = new OrderPlacedEvent(
                OrderId: aggregate.Id,
                TableNumber: aggregate.TableNumber,
                CreatedAt: aggregate.CreatedAt,
                Items: orderItemDtos
            );

            var json = JsonSerializer.Serialize(orderPlacedEvent);
            await nats.PublishAsync("events.OrderPlaced", json, cancellationToken: timeoutCts.Token);
            _logger.LogInformation("Published OrderPlacedEvent to NATS for Order {OrderId}", aggregate.Id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not publish OrderPlacedEvent to NATS: {Message}", ex.Message);
        }
    }

    private IOrderEvent DeserializeEvent(OrderEventEntity entity)
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        return entity.EventType switch
        {
            nameof(OrderCreatedEvent) => JsonSerializer.Deserialize<OrderCreatedEvent>(entity.Payload, options)!,
            nameof(OrderItemAddedEvent) => JsonSerializer.Deserialize<OrderItemAddedEvent>(entity.Payload, options)!,
            nameof(OrderItemRemovedEvent) => JsonSerializer.Deserialize<OrderItemRemovedEvent>(entity.Payload, options)!,
            nameof(OrderStatusChangedEvent) => JsonSerializer.Deserialize<OrderStatusChangedEvent>(entity.Payload, options)!,
            nameof(OrderPaidEvent) => JsonSerializer.Deserialize<OrderPaidEvent>(entity.Payload, options)!,
            nameof(OrderCrdtMergedEvent) => JsonSerializer.Deserialize<OrderCrdtMergedEvent>(entity.Payload, options)!,
            _ => throw new NotSupportedException($"Unknown order event type '{entity.EventType}'.")
        };
    }
}
