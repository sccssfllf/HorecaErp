using System.Text.Json;
using HoReCa.Contracts.Events;
using NATS.Client.Core;

namespace HoReCa.InventoryService.Services;

public class OrderPlacedEventConsumer : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IConfiguration _configuration;
    private readonly ILogger<OrderPlacedEventConsumer> _logger;

    public OrderPlacedEventConsumer(
        IServiceProvider serviceProvider,
        IConfiguration configuration,
        ILogger<OrderPlacedEventConsumer> logger)
    {
        _serviceProvider = serviceProvider;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var natsUrl = _configuration.GetValue<string>("NATS_URL") ?? "nats://localhost:4222";
        _logger.LogInformation("OrderPlacedEventConsumer started. Target NATS: {Url}", natsUrl);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var opts = new NatsOpts { Url = natsUrl };
                await using var nats = new NatsConnection(opts);
                await nats.ConnectAsync();

                _logger.LogInformation("Subscribing to NATS subject 'events.OrderPlaced'...");

                await foreach (var msg in nats.SubscribeAsync<string>("events.OrderPlaced", cancellationToken: stoppingToken))
                {
                    try
                    {
                        if (string.IsNullOrWhiteSpace(msg.Data))
                        {
                            continue;
                        }

                        var orderEvent = JsonSerializer.Deserialize<OrderPlacedEvent>(msg.Data, new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        });

                        if (orderEvent == null)
                        {
                            continue;
                        }

                        _logger.LogInformation("Processing OrderPlacedEvent for OrderId {OrderId} with {Count} items",
                            orderEvent.OrderId, orderEvent.Items.Count);

                        using var scope = _serviceProvider.CreateScope();
                        var inventoryService = scope.ServiceProvider.GetRequiredService<IInventoryService>();

                        var results = await inventoryService.ProcessOrderPlacedAsync(orderEvent, stoppingToken);
                        var totalCogs = results.Sum(r => r.TotalCogs);

                        _logger.LogInformation(
                            "Order {OrderId} FIFO write-off completed. Total COGS: {Cogs:C}, Journal entries: {EntriesCount}",
                            orderEvent.OrderId, totalCogs, results.Sum(r => r.JournalEntries.Count));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error processing OrderPlaced event from NATS");
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("NATS connection error in OrderPlacedEventConsumer: {Message}. Retrying in 5 seconds...", ex.Message);
                try
                {
                    await Task.Delay(5000, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }
}
