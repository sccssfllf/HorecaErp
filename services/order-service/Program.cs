using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using HoReCa.OrderService.Data;
using HoReCa.OrderService.Hubs;
using HoReCa.OrderService.Services;

var builder = WebApplication.CreateBuilder(args);

// Database Configuration
var connectionString = builder.Configuration.GetConnectionString("OrderDb")
    ?? "Host=localhost;Port=5432;Database=horeca_db;Username=horeca_user;Password=horeca_password;SearchPath=orders;Pooling=true;Maximum Pool Size=300;Timeout=15;";

builder.Services.AddDbContext<OrderDbContext>(options =>
{
    options.UseNpgsql(connectionString, npgsqlOptions =>
    {
        npgsqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", OrderDbContext.Schema);
    });
});

// Domain & Application Services
builder.Services.AddScoped<IOrderService, OrderService>();
builder.Services.AddHostedService<OrderPaidEventConsumer>();

// SignalR for real-time KDS and POS updates (<50ms delivery)
builder.Services.AddSignalR(options =>
{
    options.EnableDetailedErrors = true;
});

// Enable CORS for dedicated client applications (Waiter App, POS, KDS)
builder.Services.AddCors(options =>
{
    options.AddPolicy("ClientsPolicy", policy =>
    {
        policy.SetIsOriginAllowed(_ => true)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
        options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

var app = builder.Build();

// Auto-create database schema and tables cleanly per schema in shared PostgreSQL DB
using (var scope = app.Services.CreateScope())
{
    try
    {
        var dbContext = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        if (dbContext.Database.IsRelational())
        {
            var creator = dbContext.Database.GetService<IRelationalDatabaseCreator>();
            if (!await creator.ExistsAsync())
            {
                await creator.CreateAsync();
            }
            await dbContext.Database.ExecuteSqlRawAsync($"CREATE SCHEMA IF NOT EXISTS {OrderDbContext.Schema};");
            var conn = dbContext.Database.GetDbConnection();
            await conn.OpenAsync();
            int tableCount;
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = '{OrderDbContext.Schema}';";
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
        }
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning("PostgreSQL connection deferred: {Message}", ex.Message);
    }
}

app.UseCors("ClientsPolicy");
app.UseRouting();

app.MapControllers();
app.MapHub<OrderHub>("/hubs/orders");

app.Run();

public partial class Program { }
