using System.Text.Json.Serialization;

namespace HoReCa.InventoryService.Domain;

public class StockItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Unit { get; set; } = "kg"; // kg, l, pcs, portion
    public decimal QuantityOnHand { get; set; }
    public decimal MinimumThreshold { get; set; }
    public bool IsInStopList { get; set; }

    [JsonIgnore]
    public ICollection<InventoryBatch> Batches { get; set; } = new List<InventoryBatch>();
    
    [JsonIgnore]
    public ICollection<WriteOffJournal> WriteOffEntries { get; set; } = new List<WriteOffJournal>();
}

public class InventoryBatch
{
    public Guid BatchId { get; set; } = Guid.NewGuid();
    public Guid StockItemId { get; set; }
    public StockItem? StockItem { get; set; }

    public decimal QuantityInitial { get; set; }
    public decimal QuantityAvailable { get; set; }
    public decimal UnitCost { get; set; }
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class Recipe
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DishId { get; set; }
    public string DishName { get; set; } = string.Empty;
    public decimal YieldPortions { get; set; } = 1.0m;

    public ICollection<RecipeComponent> Components { get; set; } = new List<RecipeComponent>();
}

public class RecipeComponent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RecipeId { get; set; }
    [JsonIgnore]
    public Recipe? Recipe { get; set; }

    // Direct raw material OR semi-finished sub-recipe
    public Guid? StockItemId { get; set; }
    public StockItem? StockItem { get; set; }

    public Guid? SubRecipeId { get; set; }
    public Recipe? SubRecipe { get; set; }

    public decimal QuantityGross { get; set; }
    public decimal QuantityNet { get; set; }
    public decimal ColdLossPercentage { get; set; }
    public decimal HotLossPercentage { get; set; }
}

public class WriteOffJournal
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public Guid DishId { get; set; }
    public Guid StockItemId { get; set; }
    public StockItem? StockItem { get; set; }
    public Guid BatchId { get; set; }
    public InventoryBatch? Batch { get; set; }

    public decimal QuantityDeducted { get; set; }
    public decimal UnitCost { get; set; }
    public decimal TotalCost { get; set; }
    public DateTimeOffset DeductedAt { get; set; } = DateTimeOffset.UtcNow;
}
