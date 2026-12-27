using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using HoReCa.FiscalService.Data;
using HoReCa.FiscalService.Services;

var builder = WebApplication.CreateBuilder(args);

// Database configuration (Audit schema)
var rawConn = builder.Configuration.GetConnectionString("FiscalDb")
    ?? "Host=localhost;Port=5432;Database=horeca_db;Username=horeca_user;Password=horeca_password;SearchPath=audit";
var connectionString = rawConn.Contains("Maximum Pool Size")
    ? rawConn
    : $"{rawConn};Pooling=true;Maximum Pool Size=300;Timeout=15;";

builder.Services.AddDbContext<FiscalDbContext>(options =>
{
    options.UseNpgsql(connectionString, npgsqlOptions =>
    {
        npgsqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", FiscalDbContext.Schema);
    });
});

// Domain Services & Simulator Configuration
var simulatorOptions = new FiscalSimulatorOptions();
builder.Services.AddSingleton(simulatorOptions);

builder.Services.AddScoped<IFiscalSimulator, FiscalSimulator>();
builder.Services.AddScoped<IPaymentGateway, PaymentGatewaySimulator>();
builder.Services.AddScoped<ICheckoutSagaOrchestrator, CheckoutSagaOrchestrator>();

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
        var dbContext = scope.ServiceProvider.GetRequiredService<FiscalDbContext>();
        if (dbContext.Database.IsRelational())
        {
            var creator = dbContext.Database.GetService<IRelationalDatabaseCreator>();
            if (!await creator.ExistsAsync())
            {
                await creator.CreateAsync();
            }
            await dbContext.Database.ExecuteSqlRawAsync($"CREATE SCHEMA IF NOT EXISTS {FiscalDbContext.Schema};");
            var conn = dbContext.Database.GetDbConnection();
            await conn.OpenAsync();
            int tableCount;
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = '{FiscalDbContext.Schema}';";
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

app.UseRouting();
app.MapControllers();

app.Run();

public partial class Program { }
