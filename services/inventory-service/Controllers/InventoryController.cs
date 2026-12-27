using Microsoft.AspNetCore.Mvc;
using HoReCa.Contracts.Events;
using HoReCa.InventoryService.Domain;
using HoReCa.InventoryService.Services;

namespace HoReCa.InventoryService.Controllers;

[ApiController]
[Route("api/inventory")]
public class InventoryController : ControllerBase
{
    private readonly IInventoryService _inventoryService;
    private readonly ILogger<InventoryController> _logger;

    public InventoryController(IInventoryService inventoryService, ILogger<InventoryController> logger)
    {
        _inventoryService = inventoryService;
        _logger = logger;
    }

    [HttpGet("items")]
    public async Task<ActionResult<IReadOnlyList<StockItem>>> GetStockItems(CancellationToken ct)
    {
        var items = await _inventoryService.GetStockItemsAsync(ct);
        return Ok(items);
    }

    [HttpPost("items")]
    public async Task<ActionResult<StockItem>> CreateStockItem([FromBody] StockItem item, CancellationToken ct)
    {
        var created = await _inventoryService.CreateOrUpdateStockItemAsync(item, ct);
        return Ok(created);
    }

    [HttpPost("batches")]
    public async Task<ActionResult<InventoryBatch>> ReceiveBatch([FromBody] ReceiveBatchRequest request, CancellationToken ct)
    {
        var batch = await _inventoryService.ReceiveBatchAsync(request, ct);
        return Ok(batch);
    }

    [HttpGet("recipes")]
    public async Task<ActionResult<IReadOnlyList<Recipe>>> GetRecipes(CancellationToken ct)
    {
        var recipes = await _inventoryService.GetRecipesAsync(ct);
        return Ok(recipes);
    }

    [HttpPost("recipes")]
    public async Task<ActionResult<Recipe>> CreateRecipe([FromBody] Recipe recipe, CancellationToken ct)
    {
        var created = await _inventoryService.CreateRecipeAsync(recipe, ct);
        return Ok(created);
    }

    [HttpGet("stop-list")]
    public async Task<ActionResult<IReadOnlyList<StockItem>>> GetStopList(CancellationToken ct)
    {
        var stopList = await _inventoryService.GetStopListAsync(ct);
        return Ok(stopList);
    }

    [HttpPost("write-off")]
    public async Task<ActionResult<WriteOffResult>> DeductOrder(
        [FromBody] DeductOrderRequest request,
        CancellationToken ct)
    {
        var result = await _inventoryService.DeductFifoAsync(
            request.OrderId,
            request.DishId,
            request.Portions,
            ct);

        return Ok(result);
    }

    [HttpGet("journal")]
    public async Task<ActionResult<IReadOnlyList<WriteOffJournal>>> GetJournal(
        [FromQuery] int take = 100,
        CancellationToken ct = default)
    {
        var entries = await _inventoryService.GetWriteOffJournalAsync(take, ct);
        return Ok(entries);
    }
}

public record DeductOrderRequest(
    Guid OrderId,
    Guid DishId,
    decimal Portions
);
