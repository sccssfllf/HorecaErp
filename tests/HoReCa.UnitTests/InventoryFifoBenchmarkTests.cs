using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using HoReCa.Contracts.Events;
using HoReCa.InventoryService.Data;
using HoReCa.InventoryService.Domain;
using HoReCa.InventoryService.Services;
using Xunit;
using Xunit.Abstractions;

namespace HoReCa.UnitTests;

public class InventoryFifoBenchmarkTests
{
    private readonly ITestOutputHelper _output;

    public InventoryFifoBenchmarkTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private void Log(string message)
    {
        _output.WriteLine(message);
        Console.WriteLine(message);
    }

    private InventoryDbContext CreateInMemoryDbContext()
    {
        var options = new DbContextOptionsBuilder<InventoryDbContext>()
            .UseInMemoryDatabase(databaseName: "InventoryBenchmarkDb_" + Guid.NewGuid())
            .Options;

        return new InventoryDbContext(options);
    }

    [Fact]
    public async Task Benchmark_RecursiveBomExpansion_And_FifoWriteOff_10000_Operations()
    {
        using var context = CreateInMemoryDbContext();
        var eventPublisher = new TestEventPublisher();
        var service = new FifoInventoryService(context, eventPublisher, NullLogger<FifoInventoryService>.Instance);

        // =====================================================================
        // 1. SETUP DOMAIN MODEL: 4 Depth Levels of Recipes & Multi-Batch Stocks
        // =====================================================================
        
        // Raw Materials
        var beerItem = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-BEER-IPA", Name = "Craft Beer IPA", Unit = "l", QuantityOnHand = 10000, MinimumThreshold = 50 };
        var bunItem = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-BUN", Name = "Brioche Bun", Unit = "pcs", QuantityOnHand = 100000, MinimumThreshold = 100 };
        var beefItem = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-BEEF", Name = "Minced Beef", Unit = "kg", QuantityOnHand = 50000, MinimumThreshold = 50 };
        var onionItem = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-ONION", Name = "Yellow Onion", Unit = "kg", QuantityOnHand = 20000, MinimumThreshold = 20 };
        var mayoItem = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-MAYO", Name = "Craft Mayo", Unit = "kg", QuantityOnHand = 30000, MinimumThreshold = 30 };
        var mustardItem = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-MUSTARD", Name = "Dijon Mustard", Unit = "kg", QuantityOnHand = 15000, MinimumThreshold = 15 };
        var cheeseItem = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-CHEESE", Name = "Cheddar Cheese", Unit = "kg", QuantityOnHand = 25000, MinimumThreshold = 25 };
        var flourItem = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-FLOUR", Name = "Wheat Flour", Unit = "kg", QuantityOnHand = 30000, MinimumThreshold = 30 };
        var butterItem = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-BUTTER", Name = "Butter 82.5%", Unit = "kg", QuantityOnHand = 15000, MinimumThreshold = 15 };
        var milkItem = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-MILK", Name = "Whole Milk", Unit = "l", QuantityOnHand = 20000, MinimumThreshold = 20 };
        var pastaItem = new StockItem { Id = Guid.NewGuid(), Sku = "RAW-PASTA", Name = "Lasagna Sheets", Unit = "kg", QuantityOnHand = 20000, MinimumThreshold = 20 };

        context.StockItems.AddRange(beerItem, bunItem, beefItem, onionItem, mayoItem, mustardItem, cheeseItem, flourItem, butterItem, milkItem, pastaItem);

        // Seed 3 sequential FIFO Batches for each stock item (simulating batch exhaustion in FIFO order)
        var now = DateTimeOffset.UtcNow;
        var allItems = new[] { beerItem, bunItem, beefItem, onionItem, mayoItem, mustardItem, cheeseItem, flourItem, butterItem, milkItem, pastaItem };
        foreach (var item in allItems)
        {
            // Batch 1: 300 units @ 25.00 UAH (oldest, received 20 days ago) - will be exhausted first
            item.Batches.Add(new InventoryBatch
            {
                BatchId = Guid.NewGuid(),
                StockItemId = item.Id,
                QuantityInitial = 300m,
                QuantityAvailable = 300m,
                UnitCost = 25.00m,
                ReceivedAt = now.AddDays(-20)
            });
            // Batch 2: 500 units @ 28.00 UAH (received 15 days ago) - will be exhausted second
            item.Batches.Add(new InventoryBatch
            {
                BatchId = Guid.NewGuid(),
                StockItemId = item.Id,
                QuantityInitial = 500m,
                QuantityAvailable = 500m,
                UnitCost = 28.00m,
                ReceivedAt = now.AddDays(-15)
            });
            // Batch 3: Remaining bulk stock @ 30.00 UAH (newest, received 5 days ago)
            var bulkQty = Math.Max(1000m, item.QuantityOnHand - 800m);
            item.Batches.Add(new InventoryBatch
            {
                BatchId = Guid.NewGuid(),
                StockItemId = item.Id,
                QuantityInitial = bulkQty,
                QuantityAvailable = bulkQty,
                UnitCost = 30.00m,
                ReceivedAt = now.AddDays(-5)
            });
        }

        // --- LEVEL 1: Depth 1 (Single Raw Component) ---
        var beerDishId = Guid.NewGuid();
        var beerRecipe = new Recipe
        {
            Id = Guid.NewGuid(),
            DishId = beerDishId,
            DishName = "Glass of Craft Beer IPA",
            YieldPortions = 1.0m,
            Components = new List<RecipeComponent>
            {
                new() { StockItemId = beerItem.Id, QuantityGross = 0.500m, QuantityNet = 0.500m }
            }
        };

        // --- LEVEL 2: Depth 2 (Semi-finished Sauce + Base) ---
        var sauceRecipe = new Recipe
        {
            Id = Guid.NewGuid(),
            DishId = Guid.NewGuid(),
            DishName = "Semi: House Burger Sauce",
            YieldPortions = 1.0m,
            Components = new List<RecipeComponent>
            {
                new() { StockItemId = mayoItem.Id, QuantityGross = 0.700m, QuantityNet = 0.700m },
                new() { StockItemId = mustardItem.Id, QuantityGross = 0.300m, QuantityNet = 0.300m }
            }
        };

        var saladDishId = Guid.NewGuid();
        var saladRecipe = new Recipe
        {
            Id = Guid.NewGuid(),
            DishId = saladDishId,
            DishName = "Warm Cabbage & Sauce Salad",
            YieldPortions = 1.0m,
            Components = new List<RecipeComponent>
            {
                new() { StockItemId = onionItem.Id, QuantityGross = 0.150m, QuantityNet = 0.120m },
                new() { SubRecipeId = sauceRecipe.Id, QuantityGross = 0.050m }
            }
        };

        // --- LEVEL 3: Depth 3 (Multiple Sub-recipes + Raw components) ---
        var pattyRecipe = new Recipe
        {
            Id = Guid.NewGuid(),
            DishId = Guid.NewGuid(),
            DishName = "Semi: Beef Patty",
            YieldPortions = 1.0m,
            Components = new List<RecipeComponent>
            {
                new() { StockItemId = beefItem.Id, QuantityGross = 0.180m, QuantityNet = 0.150m },
                new() { StockItemId = onionItem.Id, QuantityGross = 0.030m, QuantityNet = 0.025m }
            }
        };

        var burgerDishId = Guid.NewGuid();
        var burgerRecipe = new Recipe
        {
            Id = Guid.NewGuid(),
            DishId = burgerDishId,
            DishName = "Double Craft Beef Burger",
            YieldPortions = 1.0m,
            Components = new List<RecipeComponent>
            {
                new() { StockItemId = bunItem.Id, QuantityGross = 1.0m },
                new() { StockItemId = cheeseItem.Id, QuantityGross = 0.040m },
                new() { SubRecipeId = pattyRecipe.Id, QuantityGross = 2.0m },
                new() { SubRecipeId = sauceRecipe.Id, QuantityGross = 0.060m }
            }
        };

        // --- LEVEL 4: Depth 4 (Sub-recipe inside Sub-recipe: Roux -> Bechamel -> Bolognese -> Lasagna) ---
        var rouxRecipe = new Recipe
        {
            Id = Guid.NewGuid(),
            DishId = Guid.NewGuid(),
            DishName = "Semi: White Roux Base",
            YieldPortions = 1.0m,
            Components = new List<RecipeComponent>
            {
                new() { StockItemId = flourItem.Id, QuantityGross = 0.500m },
                new() { StockItemId = butterItem.Id, QuantityGross = 0.500m }
            }
        };

        var bechamelRecipe = new Recipe
        {
            Id = Guid.NewGuid(),
            DishId = Guid.NewGuid(),
            DishName = "Semi: Bechamel Sauce",
            YieldPortions = 1.0m,
            Components = new List<RecipeComponent>
            {
                new() { SubRecipeId = rouxRecipe.Id, QuantityGross = 0.100m },
                new() { StockItemId = milkItem.Id, QuantityGross = 0.900m }
            }
        };

        var lasagnaDishId = Guid.NewGuid();
        var lasagnaRecipe = new Recipe
        {
            Id = Guid.NewGuid(),
            DishId = lasagnaDishId,
            DishName = "Signature Meat Lasagna",
            YieldPortions = 1.0m,
            Components = new List<RecipeComponent>
            {
                new() { StockItemId = pastaItem.Id, QuantityGross = 0.120m },
                new() { StockItemId = cheeseItem.Id, QuantityGross = 0.080m },
                new() { SubRecipeId = pattyRecipe.Id, QuantityGross = 1.0m },
                new() { SubRecipeId = bechamelRecipe.Id, QuantityGross = 0.150m }
            }
        };

        context.Recipes.AddRange(beerRecipe, sauceRecipe, saladRecipe, pattyRecipe, burgerRecipe, rouxRecipe, bechamelRecipe, lasagnaRecipe);
        await context.SaveChangesAsync();

        // Warm-up JIT
        for (int i = 0; i < 50; i++)
        {
            await service.ExpandRecipeBomAsync(burgerDishId, 1.0m);
        }

        // =====================================================================
        // BENCHMARK 1: Depth Scaling Analysis (Depth 1 vs 2 vs 3 vs 4)
        // =====================================================================
        var depths = new (string Name, Guid DishId, int Depth)[]
        {
            ("Рівень 1 (IPA Beer, 1 компонент)", beerDishId, 1),
            ("Рівень 2 (Salad + Sauce, 3 компоненти)", saladDishId, 2),
            ("Рівень 3 (Double Burger, 5 компонентів)", burgerDishId, 3),
            ("Рівень 4 (Lasagna, 4 рівні BOM)", lasagnaDishId, 4)
        };

        var depthStats = new List<(string Name, int Depth, double AvgUs, double P50Us, double P95Us, double P99Us, double MaxUs, double OpsPerSec)>();

        const int iterationsPerDepth = 2000;

        foreach (var (name, dishId, depth) in depths)
        {
            var latencies = new double[iterationsPerDepth];
            var sw = new Stopwatch();

            for (int i = 0; i < iterationsPerDepth; i++)
            {
                sw.Restart();
                var reqs = await service.ExpandRecipeBomAsync(dishId, 1.0m);
                sw.Stop();
                latencies[i] = sw.Elapsed.TotalMicroseconds;
            }

            Array.Sort(latencies);
            double avg = latencies.Average();
            double p50 = latencies[(int)(iterationsPerDepth * 0.50)];
            double p95 = latencies[(int)(iterationsPerDepth * 0.95)];
            double p99 = latencies[(int)(iterationsPerDepth * 0.99)];
            double max = latencies[^1];
            double opsPerSec = 1_000_000.0 / (avg > 0 ? avg : 1.0);

            depthStats.Add((name, depth, avg, p50, p95, p99, max, opsPerSec));
        }

        // =====================================================================
        // BENCHMARK 2: Serial High-Throughput BOM Expansions (10,000 Operations)
        // =====================================================================
        const int totalSerialOps = 10000;
        var allLatenciesUs = new double[totalSerialOps];
        long memBefore = GC.GetTotalMemory(true);
        var globalSw = Stopwatch.StartNew();

        for (int i = 0; i < totalSerialOps; i++)
        {
            var targetDish = (i % 2 == 0) ? burgerDishId : lasagnaDishId;
            var iterSw = Stopwatch.StartNew();
            var reqs = await service.ExpandRecipeBomAsync(targetDish, portions: 2.0m);
            iterSw.Stop();
            allLatenciesUs[i] = iterSw.Elapsed.TotalMicroseconds;
        }

        globalSw.Stop();
        long memAfter = GC.GetTotalMemory(false);

        Array.Sort(allLatenciesUs);
        double serialAvgUs = allLatenciesUs.Average();
        double serialP50Us = allLatenciesUs[(int)(totalSerialOps * 0.50)];
        double serialP90Us = allLatenciesUs[(int)(totalSerialOps * 0.90)];
        double serialP95Us = allLatenciesUs[(int)(totalSerialOps * 0.95)];
        double serialP99Us = allLatenciesUs[(int)(totalSerialOps * 0.99)];
        double serialMaxUs = allLatenciesUs[^1];
        double totalTimeMs = globalSw.Elapsed.TotalMilliseconds;
        double overallThroughput = totalSerialOps / globalSw.Elapsed.TotalSeconds;

        // =====================================================================
        // BENCHMARK 3: FIFO Multi-Batch Deductions & Journal Auditing (1,000 Deductions)
        // =====================================================================
        const int fifoDeductionsCount = 1000;
        var fifoLatenciesMs = new double[fifoDeductionsCount];
        decimal totalCogsAccumulated = 0m;
        int totalJournalEntries = 0;

        var fifoSweepSw = Stopwatch.StartNew();
        for (int i = 0; i < fifoDeductionsCount; i++)
        {
            var orderId = Guid.NewGuid();
            var deductSw = Stopwatch.StartNew();
            var result = await service.DeductFifoAsync(orderId, burgerDishId, portions: 1.0m);
            deductSw.Stop();

            fifoLatenciesMs[i] = deductSw.Elapsed.TotalMilliseconds;
            totalCogsAccumulated += result.TotalCogs;
            totalJournalEntries += result.JournalEntries.Count;
        }
        fifoSweepSw.Stop();

        Array.Sort(fifoLatenciesMs);
        double fifoAvgMs = fifoLatenciesMs.Average();
        double fifoP50Ms = fifoLatenciesMs[(int)(fifoDeductionsCount * 0.50)];
        double fifoP90Ms = fifoLatenciesMs[(int)(fifoDeductionsCount * 0.90)];
        double fifoP95Ms = fifoLatenciesMs[(int)(fifoDeductionsCount * 0.95)];
        double fifoP99Ms = fifoLatenciesMs[(int)(fifoDeductionsCount * 0.99)];
        double fifoMaxMs = fifoLatenciesMs[^1];
        double fifoThroughput = fifoDeductionsCount / fifoSweepSw.Elapsed.TotalSeconds;

        // =====================================================================
        // PRINT STRUCTURED REPORT TO TEST OUTPUT
        // =====================================================================
        Log("==========================================================================================");
        Log("   HoReCa ERP: FIFO Inventory & Recursive BOM Performance Benchmark Results              ");
        Log("==========================================================================================");
        Log($"[1] Рекурсивне розгортання специфікацій за глибиною вкладеності ({iterationsPerDepth} ітерацій на рівень):");
        Log("------------------------------------------------------------------------------------------");
        Log(string.Format("{0,-35} | {1,5} | {2,8} | {3,8} | {4,8} | {5,8} | {6,11}", 
            "Рівень складності страви", "Глиб.", "P50 (мкс)", "P95 (мкс)", "P99 (мкс)", "Max (мкс)", "Пропускна"));
        Log("------------------------------------------------------------------------------------------");

        foreach (var s in depthStats)
        {
            Log(string.Format("{0,-35} | {1,5} | {2,8:F1} | {3,8:F1} | {4,8:F1} | {5,8:F1} | {6,9:F0} оп/с",
                s.Name, s.Depth, s.P50Us, s.P95Us, s.P99Us, s.MaxUs, s.OpsPerSec));
        }

        Log("------------------------------------------------------------------------------------------");
        Log($"\n[2] Серійне навантаження BOM (10 000 сумарних розгортань Рівнів 3 та 4):");
        Log($"   - Загальний час тесту       : {totalTimeMs:F2} мс ({globalUsToS(totalTimeMs)} с)");
        Log($"   - Пропускна здатність       : {overallThroughput:F1} розгортань/с");
        Log($"   - Середня затримка (Avg)    : {serialAvgUs:F2} мкс ({serialAvgUs/1000.0:F4} мс)");
        Log($"   - Медіана (P50)             : {serialP50Us:F2} мкс ({serialP50Us/1000.0:F4} мс)");
        Log($"   - 90-й перцентиль (P90)     : {serialP90Us:F2} мкс ({serialP90Us/1000.0:F4} мс)");
        Log($"   - 95-й перцентиль (P95)     : {serialP95Us:F2} мкс ({serialP95Us/1000.0:F4} мс)");
        Log($"   - 99-й перцентиль (P99)     : {serialP99Us:F2} мкс ({serialP99Us/1000.0:F4} мс)");
        Log($"   - Максимальний сплеск (Max) : {serialMaxUs:F2} мкс ({serialMaxUs/1000.0:F4} мс)");
        Log($"   - Виділена пам'ять (Delta)  : {(memAfter - memBefore) / 1024.0:F2} КБ");

        Log($"\n[3] Партійне списання за FIFO та формування проводок (1 000 операцій чекауту):");
        Log($"   - Загальний час списання    : {fifoSweepSw.Elapsed.TotalMilliseconds:F2} мс");
        Log($"   - Пропускна здатність FIFO  : {fifoThroughput:F1} списань/с");
        Log($"   - Згенеровано проводок      : {totalJournalEntries} записів у журналі write_off_ledger");
        Log($"   - Загальна собівартість COGS: {totalCogsAccumulated:C}");
        Log($"   - Середній час списання     : {fifoAvgMs:F3} мс");
        Log($"   - Медіана (P50)             : {fifoP50Ms:F3} мс");
        Log($"   - 95-й перцентиль (P95)     : {fifoP95Ms:F3} мс");
        Log($"   - 99-й перцентиль (P99)     : {fifoP99Ms:F3} мс");
        Log($"   - Максимум (Max)            : {fifoMaxMs:F3} мс");
        Log("==========================================================================================");

        // Verification assertions
        Assert.True(overallThroughput > 500, "BOM expansion throughput must exceed 500 ops/sec");
        Assert.True(serialP99Us < 50_000, "99% of BOM expansions must complete under 50 ms");
        Assert.True(totalJournalEntries >= 1000, "At least 1000 write-off journal entries must be created");
    }

    private static string globalUsToS(double ms) => (ms / 1000.0).ToString("F3");
}
