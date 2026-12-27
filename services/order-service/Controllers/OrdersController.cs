using Microsoft.AspNetCore.Mvc;
using HoReCa.Contracts.Events;
using HoReCa.CrdtCore;
using HoReCa.OrderService.Services;

namespace HoReCa.OrderService.Controllers;

[ApiController]
[Route("api/orders")]
public class OrdersController : ControllerBase
{
    private readonly IOrderService _orderService;

    public OrdersController(IOrderService orderService)
    {
        _orderService = orderService;
    }

    [HttpPost]
    public async Task<ActionResult<OrderSummaryDto>> CreateOrder(
        [FromBody] CreateOrderRequest request,
        CancellationToken ct)
    {
        var aggregate = await _orderService.CreateOrderAsync(request, ct);
        return CreatedAtAction(nameof(GetOrderById), new { id = aggregate.Id }, aggregate.ToSummaryDto());
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<OrderSummaryDto>>> GetActiveOrders(CancellationToken ct)
    {
        var orders = await _orderService.GetActiveOrdersAsync(ct);
        return Ok(orders);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<OrderSummaryDto>> GetOrderById(Guid id, CancellationToken ct)
    {
        var aggregate = await _orderService.GetOrderAsync(id, ct);
        if (aggregate == null)
        {
            return NotFound($"Order '{id}' not found.");
        }
        return Ok(aggregate.ToSummaryDto());
    }

    [HttpPost("{id:guid}/items")]
    public async Task<ActionResult<OrderSummaryDto>> AddItem(
        Guid id,
        [FromBody] AddItemRequest request,
        CancellationToken ct)
    {
        var aggregate = await _orderService.AddItemAsync(id, request, ct);
        return Ok(aggregate.ToSummaryDto());
    }

    [HttpDelete("{id:guid}/items/{tag:guid}")]
    public async Task<ActionResult<OrderSummaryDto>> RemoveItem(
        Guid id,
        Guid tag,
        [FromQuery] string reason,
        [FromQuery] string clientId,
        [FromQuery] bool isManager = false,
        CancellationToken ct = default)
    {
        var req = new RemoveItemRequest(reason, clientId, isManager);
        var aggregate = await _orderService.RemoveItemAsync(id, tag, req, ct);
        return Ok(aggregate.ToSummaryDto());
    }

    [HttpPut("{id:guid}/status")]
    public async Task<ActionResult<OrderSummaryDto>> ChangeStatus(
        Guid id,
        [FromBody] ChangeStatusRequest request,
        CancellationToken ct)
    {
        var aggregate = await _orderService.ChangeStatusAsync(id, request, ct);
        return Ok(aggregate.ToSummaryDto());
    }

    [HttpPost("{id:guid}/pay")]
    public async Task<ActionResult<OrderSummaryDto>> RecordPayment(
        Guid id,
        [FromBody] RecordPaymentRequest request,
        CancellationToken ct)
    {
        var aggregate = await _orderService.RecordPaymentAsync(id, request, ct);
        return Ok(aggregate.ToSummaryDto());
    }

    [HttpPost("{id:guid}/sync")]
    public async Task<ActionResult<OrderSummaryDto>> SyncCrdt(
        Guid id,
        [FromBody] SyncCrdtRequest request,
        CancellationToken ct)
    {
        var aggregate = await _orderService.SyncCrdtAsync(
            id,
            request.CrdtState,
            request.ClientId,
            request.TableNumber,
            request.WaiterId,
            request.TargetStatus,
            ct);
        return Ok(aggregate.ToSummaryDto());
    }
}

public record SyncCrdtRequest(
    string ClientId,
    ORSetState<OrderItem> CrdtState,
    int? TableNumber = null,
    string? WaiterId = null,
    OrderStatus? TargetStatus = null
);
