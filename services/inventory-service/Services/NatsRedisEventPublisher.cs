using System.Text.Json;
using HoReCa.Contracts.Events;
using NATS.Client.Core;
using StackExchange.Redis;

namespace HoReCa.InventoryService.Services;

public class NatsRedisEventPublisher : IEventPublisher
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<NatsRedisEventPublisher> _logger;
    private INatsConnection? _natsConnection;
    private IConnectionMultiplexer? _redisConnection;
    private readonly SemaphoreSlim _initLock = new(1, 1);

    public NatsRedisEventPublisher(IConfiguration configuration, ILogger<NatsRedisEventPublisher> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    private async Task EnsureConnectionsAsync(CancellationToken ct)
    {
        if (_natsConnection != null && _redisConnection != null)
        {
            return;
        }

        await _initLock.WaitAsync(ct);
        try
        {
            if (_natsConnection == null)
            {
                var natsUrl = _configuration.GetValue<string>("NATS_URL") ?? "nats://localhost:4222";
                try
                {
                    var opts = new NatsOpts { Url = natsUrl };
                    var conn = new NatsConnection(opts);
                    await conn.ConnectAsync();
                    _natsConnection = conn;
                    _logger.LogInformation("Connected to NATS at {Url}", natsUrl);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Could not establish connection to NATS ({Url}): {Message}", natsUrl, ex.Message);
                }
            }

            if (_redisConnection == null)
            {
                var redisConnString = _configuration.GetValue<string>("REDIS_URL") ?? "localhost:6379,abortConnect=false";
                try
                {
                    _redisConnection = await ConnectionMultiplexer.ConnectAsync(redisConnString);
                    _logger.LogInformation("Connected to Redis at {ConnString}", redisConnString);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Could not establish connection to Redis ({ConnString}): {Message}", redisConnString, ex.Message);
                }
            }
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task PublishStockThresholdReachedAsync(StockThresholdReachedEvent evt, CancellationToken ct = default)
    {
        await EnsureConnectionsAsync(ct);
        var json = JsonSerializer.Serialize(evt);

        // Publish to NATS
        if (_natsConnection != null)
        {
            try
            {
                await _natsConnection.PublishAsync("events.StockThresholdReached", json, cancellationToken: ct);
                _logger.LogInformation("Published StockThresholdReachedEvent to NATS for SKU {Sku}", evt.Sku);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Failed to publish to NATS: {Message}", ex.Message);
            }
        }

        // Publish to Redis Stop-List set and channel
        if (_redisConnection != null && _redisConnection.IsConnected)
        {
            try
            {
                var db = _redisConnection.GetDatabase();
                await db.SetAddAsync("horeca:stop_list", evt.StockItemId.ToString());
                await db.PublishAsync(RedisChannel.Literal("horeca:stop_list:events"), json);
                _logger.LogInformation("Added {Sku} to Redis stop-list set and published event", evt.Sku);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Failed to update Redis stop-list: {Message}", ex.Message);
            }
        }
    }
}
