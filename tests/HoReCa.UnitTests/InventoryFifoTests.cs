using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using HoReCa.Contracts.Events;
using HoReCa.InventoryService.Data;
using HoReCa.InventoryService.Domain;
using HoReCa.InventoryService.Services;
using Xunit;

namespace HoReCa.UnitTests;

public class TestEventPublisher : IEventPublisher
{
    public List<StockThresholdReachedEvent> PublishedEvents { get; } = new();

    public Task PublishStockThresholdReachedAsync(StockThresholdReachedEvent evt, CancellationToken ct = default)
    {
        PublishedEvents.Add(evt);
        return Task.CompletedTask;
    }
}

public class InventoryFifoTests
{
    private InventoryDbContext CreateInMemoryDbContext()
    {
        var options = new DbContextOptionsBuilder<InventoryDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        return new InventoryDbContext(options);
    }

    [Fact]
    public async Task Test1_RecursiveBomExpansion_CalculatesCorrectGrossQuantities()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var eventPublisher = new TestEventPublisher();
        var service = new FifoInventoryService(context, eventPublisher, NullLogger<FifoInventoryService>.Instance);

        // Raw Stock Items
        var itemBun = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-BUN", Name = "Burger Bun", Unit = "pcs", QuantityOnHand = 100, MinimumThreshold = 10 };
        var itemBeef = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-BEEF", Name = "Minced Beef", Unit = "kg", QuantityOnHand = 50, MinimumThreshold = 5 };
        var itemOnion = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-ONION", Name = "Onion", Unit = "kg", QuantityOnHand = 20, MinimumThreshold = 2 };
        var itemMayo = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-MAYO", Name = "Mayonnaise", Unit = "kg", QuantityOnHand = 30, MinimumThreshold = 3 };
        var itemMustard = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-MUSTARD", Name = "Mustard", Unit = "kg", QuantityOnHand = 15, MinimumThreshold = 2 };

        context.StockItems.AddRange(itemBun, itemBeef, itemOnion, itemMayo, itemMustard);

        // Sub-Recipe 1: Burger Patty (Yield = 1 portion)
        var pattyRecipe = new Recipe
        {
            Id = Guid.NewGuid(),
            DishId = Guid.NewGuid(),
            DishName = "Semi: Beef Patty",
            YieldPortions = 1.0m,
            Components = new List<RecipeComponent>
            {
                new() { StockItemId = itemBeef.Id, QuantityGross = 0.150m, QuantityNet = 0.130m },
                new() { StockItemId = itemOnion.Id, QuantityGross = 0.020m, QuantityNet = 0.018m }
            }
        };

        // Sub-Recipe 2: Burger Sauce (Yield = 1.0 kg)
        var sauceRecipe = new Recipe
        {
            Id = Guid.NewGuid(),
            DishId = Guid.NewGuid(),
            DishName = "Semi: Secret Sauce",
            YieldPortions = 1.0m,
            Components = new List<RecipeComponent>
            {
                new() { StockItemId = itemMayo.Id, QuantityGross = 0.700m, QuantityNet = 0.700m },
                new() { StockItemId = itemMustard.Id, QuantityGross = 0.300m, QuantityNet = 0.300m }
            }
        };

        // Main Dish: Double Burger (Yield = 1 portion)
        var burgerDishId = Guid.NewGuid();
        var burgerRecipe = new Recipe
        {
            Id = Guid.NewGuid(),
            DishId = burgerDishId,
            DishName = "Double Craft Burger",
            YieldPortions = 1.0m,
            Components = new List<RecipeComponent>
            {
                new() { StockItemId = itemBun.Id, QuantityGross = 1.0m },
                new() { SubRecipeId = pattyRecipe.Id, QuantityGross = 2.0m }, // 2 patties per burger
                new() { SubRecipeId = sauceRecipe.Id, QuantityGross = 0.050m } // 50g sauce per burger
            }
        };

        context.Recipes.AddRange(pattyRecipe, sauceRecipe, burgerRecipe);
        await context.SaveChangesAsync();

        // Act: Expand for 3 burgers
        var requirements = await service.ExpandRecipeBomAsync(burgerDishId, portions: 3m);

        // Assert
        Assert.NotNull(requirements);
        Assert.Equal(5, requirements.Count);

        // 3 Burgers * 1 Bun = 3 Buns
        var bunReq = requirements.First(r => r.StockItemId == itemBun.Id);
        Assert.Equal(3.0m, bunReq.RequiredQuantity);

        // 3 Burgers * 2 Patties * 0.150 kg Beef = 0.900 kg Beef
        var beefReq = requirements.First(r => r.StockItemId == itemBeef.Id);
        Assert.Equal(0.900m, beefReq.RequiredQuantity);

        // 3 Burgers * 2 Patties * 0.020 kg Onion = 0.120 kg Onion
        var onionReq = requirements.First(r => r.StockItemId == itemOnion.Id);
        Assert.Equal(0.120m, onionReq.RequiredQuantity);

        // Sauce: 3 Burgers * 0.050 kg = 0.150 kg sauce
        // Mayo: 0.150 kg * (0.700 / 1.0) = 0.105 kg
        var mayoReq = requirements.First(r => r.StockItemId == itemMayo.Id);
        Assert.Equal(0.105m, mayoReq.RequiredQuantity);

        // Mustard: 0.150 kg * (0.300 / 1.0) = 0.045 kg
        var mustardReq = requirements.First(r => r.StockItemId == itemMustard.Id);
        Assert.Equal(0.045m, mustardReq.RequiredQuantity);
    }

    [Fact]
    public async Task Test2_FifoBatchDeduction_DeductsOldestBatchFirst()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var eventPublisher = new TestEventPublisher();
        var service = new FifoInventoryService(context, eventPublisher, NullLogger<FifoInventoryService>.Instance);

        var coffeeItem = new StockItem
        {
            Id = Guid.NewGuid(),
            Sku = "RAW-COFFEE-ARABICA",
            Name = "Specialty Coffee Beans",
            Unit = "kg",
            QuantityOnHand = 15.0m,
            MinimumThreshold = 2.0m,
            IsInStopList = false
        };

        // Oldest batch: received 5 days ago, 5 kg @ 20.00 UAH
        var batchOldest = new InventoryBatch
        {
            BatchId = Guid.NewGuid(),
            StockItemId = coffeeItem.Id,
            QuantityInitial = 5.0m,
            QuantityAvailable = 5.0m,
            UnitCost = 20.00m,
            ReceivedAt = DateTimeOffset.UtcNow.AddDays(-5)
        };

        // Newer batch: received 2 days ago, 10 kg @ 25.00 UAH
        var batchNewer = new InventoryBatch
        {
            BatchId = Guid.NewGuid(),
            StockItemId = coffeeItem.Id,
            QuantityInitial = 10.0m,
            QuantityAvailable = 10.0m,
            UnitCost = 25.00m,
            ReceivedAt = DateTimeOffset.UtcNow.AddDays(-2)
        };

        coffeeItem.Batches.Add(batchOldest);
        coffeeItem.Batches.Add(batchNewer);
        context.StockItems.Add(coffeeItem);

        var coffeeDishId = Guid.NewGuid();
        var coffeeRecipe = new Recipe
        {
            Id = Guid.NewGuid(),
            DishId = coffeeDishId,
            DishName = "Catering Coffee Service",
            YieldPortions = 1.0m,
            Components = new List<RecipeComponent>
            {
                new() { StockItemId = coffeeItem.Id, QuantityGross = 8.0m } // Requires 8 kg
            }
        };

        context.Recipes.Add(coffeeRecipe);
        await context.SaveChangesAsync();

        // Act: Deduct 1 portion (8.0 kg)
        var orderId = Guid.NewGuid();
        var result = await service.DeductFifoAsync(orderId, coffeeDishId, portions: 1.0m);

        // Assert:
        // 1. Total COGS calculation: 5 kg * 20.00 + 3 kg * 25.00 = 100 + 75 = 175.00
        Assert.Equal(175.00m, result.TotalCogs);
        Assert.Equal(2, result.JournalEntries.Count);

        // 2. Oldest batch must be completely exhausted (0 available)
        var updatedOldestBatch = await context.Batches.FindAsync(batchOldest.BatchId);
        Assert.NotNull(updatedOldestBatch);
        Assert.Equal(0m, updatedOldestBatch.QuantityAvailable);

        // 3. Newer batch must have 7 kg remaining (10 - 3)
        var updatedNewerBatch = await context.Batches.FindAsync(batchNewer.BatchId);
        Assert.NotNull(updatedNewerBatch);
        Assert.Equal(7.0m, updatedNewerBatch.QuantityAvailable);

        // 4. Overall stock balance on hand must decrease to 7 kg (15 - 8)
        var updatedItem = await context.StockItems.FindAsync(coffeeItem.Id);
        Assert.NotNull(updatedItem);
        Assert.Equal(7.0m, updatedItem.QuantityOnHand);

        // 5. Journal audit entries check
        var entry1 = result.JournalEntries.First(j => j.BatchId == batchOldest.BatchId);
        Assert.Equal(5.0m, entry1.QuantityDeducted);
        Assert.Equal(20.00m, entry1.UnitCost);
        Assert.Equal(100.00m, entry1.TotalCost);

        var entry2 = result.JournalEntries.First(j => j.BatchId == batchNewer.BatchId);
        Assert.Equal(3.0m, entry2.QuantityDeducted);
        Assert.Equal(25.00m, entry2.UnitCost);
        Assert.Equal(75.00m, entry2.TotalCost);
    }

    [Fact]
    public async Task Test3_ThresholdReached_ActivatesStopList()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var eventPublisher = new TestEventPublisher();
        var service = new FifoInventoryService(context, eventPublisher, NullLogger<FifoInventoryService>.Instance);

        var salmonItem = new StockItem
        {
            Id = Guid.NewGuid(),
            Sku = "RAW-FISH-SALMON",
            Name = "Fresh Salmon Fillet",
            Unit = "kg",
            QuantityOnHand = 5.0m,
            MinimumThreshold = 2.0m,
            IsInStopList = false
        };

        var batch = new InventoryBatch
        {
            BatchId = Guid.NewGuid(),
            StockItemId = salmonItem.Id,
            QuantityInitial = 5.0m,
            QuantityAvailable = 5.0m,
            UnitCost = 450.00m,
            ReceivedAt = DateTimeOffset.UtcNow
        };

        salmonItem.Batches.Add(batch);
        context.StockItems.Add(salmonItem);

        var salmonSteakDishId = Guid.NewGuid();
        var salmonRecipe = new Recipe
        {
            Id = Guid.NewGuid(),
            DishId = salmonSteakDishId,
            DishName = "Grilled Salmon Steak",
            YieldPortions = 1.0m,
            Components = new List<RecipeComponent>
            {
                new() { StockItemId = salmonItem.Id, QuantityGross = 0.350m } // 350g per portion
            }
        };

        context.Recipes.Add(salmonRecipe);
        await context.SaveChangesAsync();

        // Act: Order 10 portions (10 * 0.350 = 3.5 kg).
        // Remaining on hand: 5.0 - 3.5 = 1.5 kg, which is <= MinimumThreshold (2.0 kg).
        var orderId = Guid.NewGuid();
        var result = await service.DeductFifoAsync(orderId, salmonSteakDishId, portions: 10m);

        // Assert
        var updatedItem = await context.StockItems.FindAsync(salmonItem.Id);
        Assert.NotNull(updatedItem);
        Assert.Equal(1.5m, updatedItem.QuantityOnHand);
        Assert.True(updatedItem.IsInStopList, "Item must be marked as IsInStopList = true when below threshold.");

        // Event assertion
        Assert.Single(result.ThresholdEvents);
        var evt = result.ThresholdEvents[0];
        Assert.Equal(salmonItem.Id, evt.StockItemId);
        Assert.Equal("RAW-FISH-SALMON", evt.Sku);
        Assert.Equal(1.5m, evt.CurrentQuantity);
        Assert.Equal(2.0m, evt.MinimumThreshold);

        // Publisher assertion
        Assert.Single(eventPublisher.PublishedEvents);
        Assert.Equal(salmonItem.Id, eventPublisher.PublishedEvents[0].StockItemId);
    }

    [Fact]
    public async Task Test6_SeededMenuRecipes_DeductFifoSuccessfully()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var eventPublisher = new TestEventPublisher();
        var service = new FifoInventoryService(context, eventPublisher, NullLogger<FifoInventoryService>.Instance);

        // Seed initial data
        await InventoryDbSeeder.SeedInitialDataAsync(context);

        var burgerDishId = Guid.Parse("00000000-0000-0000-0000-000000000101"); // Craft Burger
        var pizzaDishId = Guid.Parse("00000000-0000-0000-0000-000000000401"); // Margherita

        var orderPlacedEvent = new OrderPlacedEvent(
            OrderId: Guid.NewGuid(),
            TableNumber: 3,
            CreatedAt: DateTimeOffset.UtcNow,
            Items: new List<OrderItemDto>
            {
                new(burgerDishId, "Крафтовий Бургер з Яловичиною", 2, 240),
                new(pizzaDishId, "Піца Маргарита D.O.P.", 1, 220)
            }
        );

        // Act
        var results = await service.ProcessOrderPlacedAsync(orderPlacedEvent);

        // Assert
        Assert.Equal(2, results.Count);
        Assert.True(results[0].TotalCogs > 0, "Burger COGS must be calculated");
        Assert.True(results[1].TotalCogs > 0, "Pizza COGS must be calculated");
        Assert.NotEmpty(results[0].JournalEntries);
        Assert.NotEmpty(results[1].JournalEntries);

        // Check stock was deducted
        var bun = await context.StockItems.FirstAsync(s => s.Sku == "RAW-BUN");
        Assert.Equal(198m, bun.QuantityOnHand); // 200 - 2

        var beef = await context.StockItems.FirstAsync(s => s.Sku == "RAW-BEEF");
        Assert.Equal(99.64m, beef.QuantityOnHand); // 100 - (2 * 0.180)
    }
}
