using HoReCa.Contracts.Events;

namespace HoReCa.InventoryService.Services;

public interface IEventPublisher
{
    Task PublishStockThresholdReachedAsync(StockThresholdReachedEvent evt, CancellationToken ct = default);
}
