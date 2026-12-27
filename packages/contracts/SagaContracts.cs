using System.Text.Json.Serialization;

namespace HoReCa.Contracts.Events;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CheckoutSagaStatus
{
    Started,
    PaymentAuthorized,
    FiscalReceiptIssued,
    StockDeductionCommitted,
    Completed,
    CompensationTriggered,
    Compensated,
    Failed
}

public record SagaReceiptItemDto(
    Guid DishId,
    string Name,
    decimal Quantity,
    decimal UnitPrice,
    decimal VatRate = 0.20m // 20% standard Ukrainian VAT
)
{
    public decimal TotalPrice => Math.Round(Quantity * UnitPrice, 2);
    public decimal VatAmount => Math.Round(TotalPrice * VatRate / (1m + VatRate), 2);
}

public record CheckoutSagaRequest(
    Guid SagaId,
    Guid OrderId,
    decimal Amount,
    string PaymentMethod,
    string CashierId,
    IReadOnlyList<SagaReceiptItemDto> Items
);

public record CheckoutSagaResult(
    Guid SagaId,
    Guid OrderId,
    CheckoutSagaStatus Status,
    string? PaymentTransactionId,
    string? FiscalReceiptNumber,
    string? FiscalCheckUrl,
    string? ErrorMessage,
    string? CompensationDetails,
    DateTimeOffset CreatedAt,
    DateTimeOffset CompletedAt
);
