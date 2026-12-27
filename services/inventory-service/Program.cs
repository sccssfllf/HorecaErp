using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using HoReCa.InventoryService.Data;
using HoReCa.InventoryService.Services;

var builder = WebApplication.CreateBuilder(args);

// Add Database Context
var connectionString = builder.Configuration.GetConnectionString("InventoryDb")
    ?? "Host=localhost;Port=5432;Database=horeca_db;Username=horeca_user;Password=horeca_password;SearchPath=inventory";

builder.Services.AddDbContext<InventoryDbContext>(options =>
{
    options.UseNpgsql(connectionString, npgsqlOptions =>
    {
        npgsqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", InventoryDbContext.Schema);
    });
});

// Add Core Services
builder.Services.AddScoped<IInventoryService, FifoInventoryService>();
builder.Services.AddSingleton<IEventPublisher, NatsRedisEventPublisher>();

// Add Background Workers
builder.Services.AddHostedService<OrderPlacedEventConsumer>();

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
        options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    });

var app = builder.Build();

// Auto-create database schema and tables cleanly per schema in shared PostgreSQL DB
using (var scope = app.Services.CreateScope())
{
    try
    {
        var dbContext = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        if (dbContext.Database.IsRelational())
        {
            var creator = dbContext.Database.GetService<IRelationalDatabaseCreator>();
            if (!await creator.ExistsAsync())
            {
                await creator.CreateAsync();
            }
            await dbContext.Database.ExecuteSqlRawAsync($"CREATE SCHEMA IF NOT EXISTS {InventoryDbContext.Schema};");
            var conn = dbContext.Database.GetDbConnection();
            await conn.OpenAsync();
            int tableCount;
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = '{InventoryDbContext.Schema}';";
                tableCount = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            }
            finally
            {
                await conn.CloseAsync();
            }
            if (tableCount == 0)
            {
                await creator.CreateTablesAsync();
            }
            await InventoryDbSeeder.SeedInitialDataAsync(dbContext);
        }
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning("PostgreSQL connection deferred: {Message}", ex.Message);
    }
}

app.UseRouting();
app.MapControllers();

app.Run();

// Make Program accessible for integration tests
public partial class Program { }
