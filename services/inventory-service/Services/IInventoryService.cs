using HoReCa.Contracts.Events;
using HoReCa.InventoryService.Domain;

namespace HoReCa.InventoryService.Services;

public record StockItemRequirement(
    Guid StockItemId,
    string StockItemName,
    string Unit,
    decimal RequiredQuantity
);

public record WriteOffResult(
    Guid OrderId,
    Guid DishId,
    decimal TotalCogs,
    IReadOnlyList<WriteOffJournal> JournalEntries,
    IReadOnlyList<StockThresholdReachedEvent> ThresholdEvents
);

public record ReceiveBatchRequest(
    Guid StockItemId,
    decimal Quantity,
    decimal UnitCost,
    DateTimeOffset? ReceivedAt = null
);

public interface IInventoryService
{
    Task<List<StockItemRequirement>> ExpandRecipeBomAsync(Guid dishId, decimal portions, CancellationToken ct = default);
    Task<WriteOffResult> DeductFifoAsync(Guid orderId, Guid dishId, decimal portions, CancellationToken ct = default);
    Task<List<WriteOffResult>> ProcessOrderPlacedAsync(OrderPlacedEvent orderEvent, CancellationToken ct = default);
    Task<InventoryBatch> ReceiveBatchAsync(ReceiveBatchRequest request, CancellationToken ct = default);
    Task<StockItem> CreateOrUpdateStockItemAsync(StockItem item, CancellationToken ct = default);
    Task<IReadOnlyList<StockItem>> GetStockItemsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<StockItem>> GetStopListAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Recipe>> GetRecipesAsync(CancellationToken ct = default);
    Task<Recipe> CreateRecipeAsync(Recipe recipe, CancellationToken ct = default);
    Task<IReadOnlyList<WriteOffJournal>> GetWriteOffJournalAsync(int take = 100, CancellationToken ct = default);
}
