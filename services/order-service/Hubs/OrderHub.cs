using Microsoft.AspNetCore.SignalR;
using HoReCa.Contracts.Events;

namespace HoReCa.OrderService.Hubs;

public interface IOrderHubClient
{
    Task OrderCreated(OrderSummaryDto order);
    Task OrderUpdated(OrderSummaryDto order);
    Task OrderStatusChanged(Guid orderId, OrderStatus newStatus, string station);
    Task OrderItemStatusUpdated(Guid orderId, Guid itemTag, string status);
}

public class OrderHub : Hub<IOrderHubClient>
{
    private readonly ILogger<OrderHub> _logger;

    public OrderHub(ILogger<OrderHub> logger)
    {
        _logger = logger;
    }

    public async Task JoinStation(string stationName)
    {
        var groupName = $"station_{stationName.ToLowerInvariant()}";
        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
        _logger.LogInformation("Connection {ConnectionId} joined station group {GroupName}", Context.ConnectionId, groupName);
    }

    public async Task LeaveStation(string stationName)
    {
        var groupName = $"station_{stationName.ToLowerInvariant()}";
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, groupName);
        _logger.LogInformation("Connection {ConnectionId} left station group {GroupName}", Context.ConnectionId, groupName);
    }

    public async Task JoinOrder(Guid orderId)
    {
        var groupName = $"order_{orderId}";
        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
    }
}
