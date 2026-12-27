using Microsoft.EntityFrameworkCore;
using HoReCa.Contracts.Events;
using HoReCa.InventoryService.Data;
using HoReCa.InventoryService.Domain;

namespace HoReCa.InventoryService.Services;

public class FifoInventoryService : IInventoryService
{
    private readonly InventoryDbContext _context;
    private readonly IEventPublisher _eventPublisher;
    private readonly ILogger<FifoInventoryService> _logger;

    public FifoInventoryService(
        InventoryDbContext context,
        IEventPublisher eventPublisher,
        ILogger<FifoInventoryService> logger)
    {
        _context = context;
        _eventPublisher = eventPublisher;
        _logger = logger;
    }

    public async Task<List<StockItemRequirement>> ExpandRecipeBomAsync(Guid dishId, decimal portions, CancellationToken ct = default)
    {
        if (portions <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(portions), "Portions must be greater than zero.");
        }

        var rootRecipe = await _context.Recipes
            .Include(r => r.Components)
                .ThenInclude(c => c.StockItem)
            .Include(r => r.Components)
                .ThenInclude(c => c.SubRecipe)
            .FirstOrDefaultAsync(r => r.DishId == dishId || r.Id == dishId, ct);

        if (rootRecipe == null)
        {
            throw new KeyNotFoundException($"Recipe for dish ID '{dishId}' not found.");
        }

        var accumulator = new Dictionary<Guid, (StockItem Item, decimal Quantity)>();
        var visited = new HashSet<Guid>();

        await TraverseRecipeAsync(rootRecipe, portions, accumulator, visited, ct);

        return accumulator.Values.Select(entry => new StockItemRequirement(
            StockItemId: entry.Item.Id,
            StockItemName: entry.Item.Name,
            Unit: entry.Item.Unit,
            RequiredQuantity: Math.Round(entry.Quantity, 4)
        )).ToList();
    }

    private async Task TraverseRecipeAsync(
        Recipe recipe,
        decimal requiredPortions,
        Dictionary<Guid, (StockItem Item, decimal Quantity)> accumulator,
        HashSet<Guid> visited,
        CancellationToken ct)
    {
        if (!visited.Add(recipe.Id))
        {
            throw new InvalidOperationException($"Cycle detected in Recipe BOM expansion for dish '{recipe.DishName}' (RecipeId: {recipe.Id}).");
        }

        var yieldFactor = recipe.YieldPortions > 0 ? recipe.YieldPortions : 1.0m;
        var multiplier = requiredPortions / yieldFactor;

        foreach (var component in recipe.Components)
        {
            var componentGross = component.QuantityGross * multiplier;

            if (component.SubRecipeId.HasValue)
            {
                var subRecipe = component.SubRecipe ?? await _context.Recipes
                    .Include(r => r.Components)
                        .ThenInclude(c => c.StockItem)
                    .Include(r => r.Components)
                        .ThenInclude(c => c.SubRecipe)
                    .FirstOrDefaultAsync(r => r.Id == component.SubRecipeId.Value, ct);

                if (subRecipe == null)
                {
                    throw new KeyNotFoundException($"Sub-recipe with ID '{component.SubRecipeId}' not found in BOM of '{recipe.DishName}'.");
                }

                await TraverseRecipeAsync(subRecipe, componentGross, accumulator, visited, ct);
            }
            else if (component.StockItemId.HasValue)
            {
                var stockItem = component.StockItem ?? await _context.StockItems
                    .FirstOrDefaultAsync(s => s.Id == component.StockItemId.Value, ct);

                if (stockItem == null)
                {
                    throw new KeyNotFoundException($"StockItem with ID '{component.StockItemId}' not found in BOM of '{recipe.DishName}'.");
                }

                if (accumulator.TryGetValue(stockItem.Id, out var existing))
                {
                    accumulator[stockItem.Id] = (existing.Item, existing.Quantity + componentGross);
                }
                else
                {
                    accumulator[stockItem.Id] = (stockItem, componentGross);
                }
            }
        }

        visited.Remove(recipe.Id);
    }

    public async Task<WriteOffResult> DeductFifoAsync(Guid orderId, Guid dishId, decimal portions, CancellationToken ct = default)
    {
        var requirements = await ExpandRecipeBomAsync(dishId, portions, ct);
        var journalEntries = new List<WriteOffJournal>();
        var thresholdEvents = new List<StockThresholdReachedEvent>();
        decimal totalCogs = 0m;

        // Perform transactional FIFO deduction (if running against relational database)
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (_context.Database.IsRelational())
        {
            transaction = await _context.Database.BeginTransactionAsync(ct);
        }

        try
        {
            foreach (var req in requirements)
            {
                var stockItem = await _context.StockItems
                    .Include(s => s.Batches)
                    .FirstOrDefaultAsync(s => s.Id == req.StockItemId, ct);

                if (stockItem == null)
                {
                    throw new KeyNotFoundException($"StockItem '{req.StockItemName}' (ID: {req.StockItemId}) not found.");
                }

                // Check overall stock
                if (stockItem.QuantityOnHand < req.RequiredQuantity)
                {
                    throw new InvalidOperationException(
                        $"Insufficient stock for '{stockItem.Name}' ({stockItem.Sku}). " +
                        $"Required: {req.RequiredQuantity} {stockItem.Unit}, Available: {stockItem.QuantityOnHand} {stockItem.Unit}.");
                }

                // Retrieve active batches ordered by FIFO (ReceivedAt ASC)
                var activeBatches = stockItem.Batches
                    .Where(b => b.QuantityAvailable > 0)
                    .OrderBy(b => b.ReceivedAt)
                    .ToList();

                decimal remainingToDeduct = req.RequiredQuantity;

                foreach (var batch in activeBatches)
                {
                    var deductionFromBatch = Math.Min(batch.QuantityAvailable, remainingToDeduct);
                    batch.QuantityAvailable -= deductionFromBatch;
                    remainingToDeduct -= deductionFromBatch;

                    var entryCost = deductionFromBatch * batch.UnitCost;
                    totalCogs += entryCost;

                    var entry = new WriteOffJournal
                    {
                        OrderId = orderId,
                        DishId = dishId,
                        StockItemId = stockItem.Id,
                        BatchId = batch.BatchId,
                        QuantityDeducted = deductionFromBatch,
                        UnitCost = batch.UnitCost,
                        TotalCost = entryCost,
                        DeductedAt = DateTimeOffset.UtcNow
                    };

                    _context.WriteOffLedger.Add(entry);
                    journalEntries.Add(entry);

                    if (remainingToDeduct <= 0)
                    {
                        break;
                    }
                }

                if (remainingToDeduct > 0)
                {
                    throw new InvalidOperationException(
                        $"Batch inventory deficit for '{stockItem.Name}'. Remaining unfulfilled: {remainingToDeduct} {stockItem.Unit}.");
                }

                // Decrement total on hand
                stockItem.QuantityOnHand -= req.RequiredQuantity;

                // Threshold & Stop-list check
                if (stockItem.QuantityOnHand <= stockItem.MinimumThreshold)
                {
                    stockItem.IsInStopList = true;
                    var thresholdEvent = new StockThresholdReachedEvent(
                        StockItemId: stockItem.Id,
                        Sku: stockItem.Sku,
                        Name: stockItem.Name,
                        CurrentQuantity: stockItem.QuantityOnHand,
                        MinimumThreshold: stockItem.MinimumThreshold,
                        Timestamp: DateTimeOffset.UtcNow
                    );
                    thresholdEvents.Add(thresholdEvent);
                    _logger.LogWarning(
                        "Stop-list activated for item '{Name}' ({Sku}): Current = {Current}, Threshold = {Threshold}",
                        stockItem.Name, stockItem.Sku, stockItem.QuantityOnHand, stockItem.MinimumThreshold);
                }
            }

            await _context.SaveChangesAsync(ct);
            if (transaction != null)
            {
                await transaction.CommitAsync(ct);
            }
        }
        catch (Exception ex)
        {
            if (transaction != null)
            {
                await transaction.RollbackAsync(ct);
            }
            _logger.LogError(ex, "FIFO deduction failed for OrderId '{OrderId}', DishId '{DishId}'", orderId, dishId);
            throw;
        }
        finally
        {
            if (transaction != null)
            {
                await transaction.DisposeAsync();
            }
        }

        // Publish threshold events outside transaction
        foreach (var evt in thresholdEvents)
        {
            await _eventPublisher.PublishStockThresholdReachedAsync(evt, ct);
        }

        return new WriteOffResult(orderId, dishId, totalCogs, journalEntries, thresholdEvents);
    }

    public async Task<List<WriteOffResult>> ProcessOrderPlacedAsync(OrderPlacedEvent orderEvent, CancellationToken ct = default)
    {
        var results = new List<WriteOffResult>();
        foreach (var item in orderEvent.Items)
        {
            try
            {
                var result = await DeductFifoAsync(orderEvent.OrderId, item.DishId, item.Quantity, ct);
                results.Add(result);
            }
            catch (KeyNotFoundException knf)
            {
                _logger.LogWarning("Skipping FIFO write-off for Dish '{DishName}' ({DishId}) in Order {OrderId}: {Message}",
                    item.DishName, item.DishId, orderEvent.OrderId, knf.Message);
            }
            catch (InvalidOperationException invEx)
            {
                _logger.LogWarning("Deficit during FIFO write-off for Dish '{DishName}' ({DishId}) in Order {OrderId}: {Message}",
                    item.DishName, item.DishId, orderEvent.OrderId, invEx.Message);
            }
        }
        return results;
    }

    public async Task<InventoryBatch> ReceiveBatchAsync(ReceiveBatchRequest request, CancellationToken ct = default)
    {
        var stockItem = await _context.StockItems.FirstOrDefaultAsync(s => s.Id == request.StockItemId, ct);
        if (stockItem == null)
        {
            throw new KeyNotFoundException($"StockItem with ID '{request.StockItemId}' not found.");
        }

        var batch = new InventoryBatch
        {
            StockItemId = request.StockItemId,
            QuantityInitial = request.Quantity,
            QuantityAvailable = request.Quantity,
            UnitCost = request.UnitCost,
            ReceivedAt = request.ReceivedAt ?? DateTimeOffset.UtcNow
        };

        _context.Batches.Add(batch);
        stockItem.QuantityOnHand += request.Quantity;

        if (stockItem.QuantityOnHand > stockItem.MinimumThreshold)
        {
            stockItem.IsInStopList = false;
        }

        await _context.SaveChangesAsync(ct);
        return batch;
    }

    public async Task<StockItem> CreateOrUpdateStockItemAsync(StockItem item, CancellationToken ct = default)
    {
        var existing = await _context.StockItems.FirstOrDefaultAsync(s => s.Id == item.Id || s.Sku == item.Sku, ct);
        if (existing == null)
        {
            item.IsInStopList = item.QuantityOnHand <= item.MinimumThreshold;
            _context.StockItems.Add(item);
            await _context.SaveChangesAsync(ct);
            return item;
        }

        existing.Name = item.Name;
        existing.Unit = item.Unit;
        existing.MinimumThreshold = item.MinimumThreshold;
        existing.IsInStopList = existing.QuantityOnHand <= existing.MinimumThreshold;

        await _context.SaveChangesAsync(ct);
        return existing;
    }

    public async Task<IReadOnlyList<StockItem>> GetStockItemsAsync(CancellationToken ct = default)
    {
        return await _context.StockItems
            .Include(s => s.Batches.Where(b => b.QuantityAvailable > 0).OrderBy(b => b.ReceivedAt))
            .AsNoTracking()
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<StockItem>> GetStopListAsync(CancellationToken ct = default)
    {
        return await _context.StockItems
            .Where(s => s.IsInStopList)
            .AsNoTracking()
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Recipe>> GetRecipesAsync(CancellationToken ct = default)
    {
        return await _context.Recipes
            .Include(r => r.Components)
                .ThenInclude(c => c.StockItem)
            .Include(r => r.Components)
                .ThenInclude(c => c.SubRecipe)
            .AsNoTracking()
            .ToListAsync(ct);
    }

    public async Task<Recipe> CreateRecipeAsync(Recipe recipe, CancellationToken ct = default)
    {
        _context.Recipes.Add(recipe);
        await _context.SaveChangesAsync(ct);
        return recipe;
    }

    public async Task<IReadOnlyList<WriteOffJournal>> GetWriteOffJournalAsync(int take = 100, CancellationToken ct = default)
    {
        return await _context.WriteOffLedger
            .Include(w => w.StockItem)
            .OrderByDescending(w => w.DeductedAt)
            .Take(take)
            .AsNoTracking()
            .ToListAsync(ct);
    }
}
