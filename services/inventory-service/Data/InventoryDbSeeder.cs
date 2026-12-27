using Microsoft.EntityFrameworkCore;
using HoReCa.InventoryService.Domain;

namespace HoReCa.InventoryService.Data;

public static class InventoryDbSeeder
{
    public static async Task SeedInitialDataAsync(InventoryDbContext context, CancellationToken ct = default)
    {
        // 1. Seed Stock Items & Batches if empty
        if (!await context.StockItems.AnyAsync(ct))
        {
            var rawItems = new List<(Guid Id, string Sku, string Name, string Unit, decimal Qty, decimal MinThreshold, decimal UnitCost)>
            {
                (Guid.Parse("10000000-0000-0000-0000-000000000001"), "RAW-BUN", "Булочка бріош", "pcs", 200m, 20m, 12m),
                (Guid.Parse("10000000-0000-0000-0000-000000000002"), "RAW-BEEF", "Яловичина витримана (фарш)", "kg", 100m, 10m, 280m),
                (Guid.Parse("10000000-0000-0000-0000-000000000003"), "RAW-CHICKEN", "Куряче філе", "kg", 80m, 10m, 160m),
                (Guid.Parse("10000000-0000-0000-0000-000000000004"), "RAW-RIBEYE", "Стейк Рібай (Dry Aged)", "kg", 50m, 5m, 650m),
                (Guid.Parse("10000000-0000-0000-0000-000000000005"), "RAW-CHEDDAR", "Сир Чеддер", "kg", 30m, 5m, 320m),
                (Guid.Parse("10000000-0000-0000-0000-000000000006"), "RAW-BACON", "Бекон с/к", "kg", 25m, 4m, 290m),
                (Guid.Parse("10000000-0000-0000-0000-000000000007"), "RAW-TOMATO", "Томати свіжі", "kg", 60m, 10m, 85m),
                (Guid.Parse("10000000-0000-0000-0000-000000000008"), "RAW-LETTUCE", "Салат Айсберг / Ромен", "kg", 40m, 5m, 110m),
                (Guid.Parse("10000000-0000-0000-0000-000000000009"), "RAW-PARMESAN", "Сир Пармезан 24 міс.", "kg", 25m, 3m, 520m),
                (Guid.Parse("10000000-0000-0000-0000-000000000010"), "RAW-BURRATA", "Сир Бурата 150г", "pcs", 50m, 8m, 95m),
                (Guid.Parse("10000000-0000-0000-0000-000000000011"), "RAW-FLOUR", "Борошно пшеничне тонкого помелу", "kg", 150m, 20m, 30m),
                (Guid.Parse("10000000-0000-0000-0000-000000000012"), "RAW-MOZZARELLA", "Сир Моцарела", "kg", 80m, 12m, 240m),
                (Guid.Parse("10000000-0000-0000-0000-000000000013"), "RAW-GORGONZOLA", "Сир Горгонзола", "kg", 20m, 3m, 480m),
                (Guid.Parse("10000000-0000-0000-0000-000000000014"), "RAW-TRUFFLE-HONEY", "Трюфельний мед", "kg", 10m, 1m, 850m),
                (Guid.Parse("10000000-0000-0000-0000-000000000015"), "RAW-BEER-IPA", "Крафтове Пиво IPA (кег)", "l", 200m, 25m, 60m),
                (Guid.Parse("10000000-0000-0000-0000-000000000016"), "RAW-APEROL", "Лікер Aperol", "l", 30m, 5m, 450m),
                (Guid.Parse("10000000-0000-0000-0000-000000000017"), "RAW-PROSECCO", "Вино ігристе Prosecco DOC", "l", 50m, 8m, 280m),
                (Guid.Parse("10000000-0000-0000-0000-000000000018"), "RAW-SODA", "Содова вода газована", "l", 100m, 15m, 20m),
                (Guid.Parse("10000000-0000-0000-0000-000000000019"), "RAW-BERRIES", "Пюре лісових ягід", "kg", 40m, 5m, 180m)
            };

            foreach (var item in rawItems)
            {
                var stockItem = new StockItem
                {
                    Id = item.Id,
                    Sku = item.Sku,
                    Name = item.Name,
                    Unit = item.Unit,
                    QuantityOnHand = item.Qty,
                    MinimumThreshold = item.MinThreshold,
                    IsInStopList = false
                };

                var initialBatch = new InventoryBatch
                {
                    BatchId = Guid.NewGuid(),
                    StockItemId = stockItem.Id,
                    QuantityInitial = item.Qty,
                    QuantityAvailable = item.Qty,
                    UnitCost = item.UnitCost,
                    ReceivedAt = DateTimeOffset.UtcNow.AddDays(-3)
                };

                stockItem.Batches.Add(initialBatch);
                context.StockItems.Add(stockItem);
            }

            await context.SaveChangesAsync(ct);
        }

        // 2. Seed Dish Recipes if empty
        if (!await context.Recipes.AnyAsync(ct))
        {
            var bunId = Guid.Parse("10000000-0000-0000-0000-000000000001");
            var beefId = Guid.Parse("10000000-0000-0000-0000-000000000002");
            var chickenId = Guid.Parse("10000000-0000-0000-0000-000000000003");
            var ribeyeId = Guid.Parse("10000000-0000-0000-0000-000000000004");
            var cheddarId = Guid.Parse("10000000-0000-0000-0000-000000000005");
            var baconId = Guid.Parse("10000000-0000-0000-0000-000000000006");
            var tomatoId = Guid.Parse("10000000-0000-0000-0000-000000000007");
            var lettuceId = Guid.Parse("10000000-0000-0000-0000-000000000008");
            var parmesanId = Guid.Parse("10000000-0000-0000-0000-000000000009");
            var burrataId = Guid.Parse("10000000-0000-0000-0000-000000000010");
            var flourId = Guid.Parse("10000000-0000-0000-0000-000000000011");
            var mozzarellaId = Guid.Parse("10000000-0000-0000-0000-000000000012");
            var gorgonzolaId = Guid.Parse("10000000-0000-0000-0000-000000000013");
            var honeyId = Guid.Parse("10000000-0000-0000-0000-000000000014");
            var beerIpaId = Guid.Parse("10000000-0000-0000-0000-000000000015");
            var aperolId = Guid.Parse("10000000-0000-0000-0000-000000000016");
            var proseccoId = Guid.Parse("10000000-0000-0000-0000-000000000017");
            var sodaId = Guid.Parse("10000000-0000-0000-0000-000000000018");
            var berriesId = Guid.Parse("10000000-0000-0000-0000-000000000019");

            var recipes = new List<Recipe>
            {
                // 1. Крафтовий Бургер з Яловичиною
                new()
                {
                    DishId = Guid.Parse("00000000-0000-0000-0000-000000000101"),
                    DishName = "Крафтовий Бургер з Яловичиною",
                    YieldPortions = 1.0m,
                    Components = new List<RecipeComponent>
                    {
                        new() { StockItemId = bunId, QuantityGross = 1.0m, QuantityNet = 1.0m },
                        new() { StockItemId = beefId, QuantityGross = 0.180m, QuantityNet = 0.150m, ColdLossPercentage = 16.67m },
                        new() { StockItemId = cheddarId, QuantityGross = 0.040m, QuantityNet = 0.040m },
                        new() { StockItemId = tomatoId, QuantityGross = 0.040m, QuantityNet = 0.035m },
                        new() { StockItemId = lettuceId, QuantityGross = 0.030m, QuantityNet = 0.025m }
                    }
                },
                // 2. Кріспі Чікен Бургер
                new()
                {
                    DishId = Guid.Parse("00000000-0000-0000-0000-000000000102"),
                    DishName = "Кріспі Чікен Бургер",
                    YieldPortions = 1.0m,
                    Components = new List<RecipeComponent>
                    {
                        new() { StockItemId = bunId, QuantityGross = 1.0m, QuantityNet = 1.0m },
                        new() { StockItemId = chickenId, QuantityGross = 0.160m, QuantityNet = 0.140m, ColdLossPercentage = 12.5m },
                        new() { StockItemId = cheddarId, QuantityGross = 0.030m, QuantityNet = 0.030m },
                        new() { StockItemId = lettuceId, QuantityGross = 0.030m, QuantityNet = 0.025m }
                    }
                },
                // 3. Стейк Рібай (Dry Aged)
                new()
                {
                    DishId = Guid.Parse("00000000-0000-0000-0000-000000000201"),
                    DishName = "Стейк Рібай (Dry Aged)",
                    YieldPortions = 1.0m,
                    Components = new List<RecipeComponent>
                    {
                        new() { StockItemId = ribeyeId, QuantityGross = 0.350m, QuantityNet = 0.300m, HotLossPercentage = 14.28m }
                    }
                },
                // 4. Салат Цезар з Куркою гриль
                new()
                {
                    DishId = Guid.Parse("00000000-0000-0000-0000-000000000301"),
                    DishName = "Салат Цезар з Куркою гриль",
                    YieldPortions = 1.0m,
                    Components = new List<RecipeComponent>
                    {
                        new() { StockItemId = chickenId, QuantityGross = 0.120m, QuantityNet = 0.100m },
                        new() { StockItemId = lettuceId, QuantityGross = 0.100m, QuantityNet = 0.080m },
                        new() { StockItemId = parmesanId, QuantityGross = 0.030m, QuantityNet = 0.030m },
                        new() { StockItemId = tomatoId, QuantityGross = 0.050m, QuantityNet = 0.045m }
                    }
                },
                // 5. Салат з Буратою та Томатами
                new()
                {
                    DishId = Guid.Parse("00000000-0000-0000-0000-000000000302"),
                    DishName = "Салат з Буратою та Томатами",
                    YieldPortions = 1.0m,
                    Components = new List<RecipeComponent>
                    {
                        new() { StockItemId = burrataId, QuantityGross = 1.0m, QuantityNet = 1.0m },
                        new() { StockItemId = tomatoId, QuantityGross = 0.150m, QuantityNet = 0.140m },
                        new() { StockItemId = lettuceId, QuantityGross = 0.040m, QuantityNet = 0.035m }
                    }
                },
                // 6. Піца Маргарита D.O.P.
                new()
                {
                    DishId = Guid.Parse("00000000-0000-0000-0000-000000000401"),
                    DishName = "Піца Маргарита D.O.P.",
                    YieldPortions = 1.0m,
                    Components = new List<RecipeComponent>
                    {
                        new() { StockItemId = flourId, QuantityGross = 0.220m, QuantityNet = 0.220m },
                        new() { StockItemId = mozzarellaId, QuantityGross = 0.120m, QuantityNet = 0.120m },
                        new() { StockItemId = tomatoId, QuantityGross = 0.080m, QuantityNet = 0.075m }
                    }
                },
                // 7. Піца 4 Сири з Трюфельним медом
                new()
                {
                    DishId = Guid.Parse("00000000-0000-0000-0000-000000000402"),
                    DishName = "Піца 4 Сири з Трюфельним медом",
                    YieldPortions = 1.0m,
                    Components = new List<RecipeComponent>
                    {
                        new() { StockItemId = flourId, QuantityGross = 0.220m, QuantityNet = 0.220m },
                        new() { StockItemId = mozzarellaId, QuantityGross = 0.080m, QuantityNet = 0.080m },
                        new() { StockItemId = gorgonzolaId, QuantityGross = 0.040m, QuantityNet = 0.040m },
                        new() { StockItemId = parmesanId, QuantityGross = 0.030m, QuantityNet = 0.030m },
                        new() { StockItemId = honeyId, QuantityGross = 0.020m, QuantityNet = 0.020m }
                    }
                },
                // 8. Крафтове Пиво IPA 0.5L
                new()
                {
                    DishId = Guid.Parse("00000000-0000-0000-0000-000000000501"),
                    DishName = "Крафтове Пиво IPA 0.5L",
                    YieldPortions = 1.0m,
                    Components = new List<RecipeComponent>
                    {
                        new() { StockItemId = beerIpaId, QuantityGross = 0.500m, QuantityNet = 0.500m }
                    }
                },
                // 9. Коктейль Aperol Spritz
                new()
                {
                    DishId = Guid.Parse("00000000-0000-0000-0000-000000000502"),
                    DishName = "Коктейль Aperol Spritz",
                    YieldPortions = 1.0m,
                    Components = new List<RecipeComponent>
                    {
                        new() { StockItemId = aperolId, QuantityGross = 0.060m, QuantityNet = 0.060m },
                        new() { StockItemId = proseccoId, QuantityGross = 0.090m, QuantityNet = 0.090m },
                        new() { StockItemId = sodaId, QuantityGross = 0.030m, QuantityNet = 0.030m }
                    }
                },
                // 10. Лимонад Ягідний 0.4L
                new()
                {
                    DishId = Guid.Parse("00000000-0000-0000-0000-000000000503"),
                    DishName = "Лимонад Ягідний 0.4L",
                    YieldPortions = 1.0m,
                    Components = new List<RecipeComponent>
                    {
                        new() { StockItemId = berriesId, QuantityGross = 0.080m, QuantityNet = 0.080m },
                        new() { StockItemId = sodaId, QuantityGross = 0.320m, QuantityNet = 0.320m }
                    }
                }
            };

            context.Recipes.AddRange(recipes);
            await context.SaveChangesAsync(ct);
        }
    }
}
