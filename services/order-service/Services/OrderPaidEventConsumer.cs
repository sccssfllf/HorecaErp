using System.Text.Json;
using HoReCa.Contracts.Events;
using NATS.Client.Core;

namespace HoReCa.OrderService.Services;

public class OrderPaidEventConsumer : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IConfiguration _configuration;
    private readonly ILogger<OrderPaidEventConsumer> _logger;

    public OrderPaidEventConsumer(
        IServiceProvider serviceProvider,
        IConfiguration configuration,
        ILogger<OrderPaidEventConsumer> logger)
    {
        _serviceProvider = serviceProvider;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var natsUrl = _configuration.GetValue<string>("NATS_URL") ?? "nats://localhost:4222";
        _logger.LogInformation("OrderPaidEventConsumer started. Target NATS: {Url}", natsUrl);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var opts = new NatsOpts { Url = natsUrl };
                await using var nats = new NatsConnection(opts);
                await nats.ConnectAsync();

                _logger.LogInformation("Subscribing to NATS subject 'events.OrderPaid'...");

                await foreach (var msg in nats.SubscribeAsync<string>("events.OrderPaid", cancellationToken: stoppingToken))
                {
                    try
                    {
                        if (string.IsNullOrWhiteSpace(msg.Data))
                        {
                            continue;
                        }

                        var paidEvent = JsonSerializer.Deserialize<OrderPaidEvent>(msg.Data, new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        });

                        if (paidEvent == null)
                        {
                            continue;
                        }

                        using var scope = _serviceProvider.CreateScope();
                        var orderService = scope.ServiceProvider.GetRequiredService<IOrderService>();
                        var existing = await orderService.GetOrderAsync(paidEvent.OrderId, stoppingToken);

                        if (existing == null)
                        {
                            _logger.LogDebug("Ignoring OrderPaidEvent for unknown/synthetic Order {OrderId}", paidEvent.OrderId);
                            continue;
                        }

                        await orderService.RecordPaymentAsync(
                            paidEvent.OrderId,
                            new RecordPaymentRequest(paidEvent.Amount, paidEvent.PaymentMethod, paidEvent.TransactionId),
                            stoppingToken);

                        _logger.LogInformation(
                            "Processed OrderPaidEvent for Order {OrderId}: Amount {Amount:C}, TxId {TxId}",
                            paidEvent.OrderId, paidEvent.Amount, paidEvent.TransactionId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error processing OrderPaid event from NATS");
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("NATS connection error in OrderPaidEventConsumer: {Message}. Retrying in 5 seconds...", ex.Message);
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
