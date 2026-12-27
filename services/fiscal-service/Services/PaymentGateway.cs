namespace HoReCa.FiscalService.Services;

public record PaymentAuthorizationResult(
    bool IsSuccess,
    string? TransactionId,
    string? ErrorMessage = null
);

public record PaymentRefundResult(
    bool IsSuccess,
    string? RefundId,
    string? ErrorMessage = null
);

public interface IPaymentGateway
{
    Task<PaymentAuthorizationResult> AuthorizePaymentAsync(Guid orderId, decimal amount, string paymentMethod, CancellationToken ct = default);
    Task<PaymentRefundResult> RefundPaymentAsync(string transactionId, decimal amount, string reason, CancellationToken ct = default);
}

public class PaymentGatewaySimulator : IPaymentGateway
{
    private readonly ILogger<PaymentGatewaySimulator> _logger;
    public bool SimulateDeclinedPayment { get; set; }
    public List<(string TransactionId, decimal Amount, string Reason)> RefundLog { get; } = new();

    public PaymentGatewaySimulator(ILogger<PaymentGatewaySimulator> logger)
    {
        _logger = logger;
    }

    public async Task<PaymentAuthorizationResult> AuthorizePaymentAsync(Guid orderId, decimal amount, string paymentMethod, CancellationToken ct = default)
    {
        _logger.LogInformation("Authorizing payment for Order {OrderId}: {Amount:C} via {Method}", orderId, amount, paymentMethod);

        await Task.Delay(20, ct);

        if (SimulateDeclinedPayment)
        {
            _logger.LogWarning("Payment authorization declined for Order {OrderId}", orderId);
            return new PaymentAuthorizationResult(false, null, "Payment declined: Insufficient funds or card expired.");
        }

        var txId = $"TX-{Guid.NewGuid():N}"[..18].ToUpperInvariant();
        _logger.LogInformation("Payment authorized successfully. TxId: {TxId}", txId);
        return new PaymentAuthorizationResult(true, txId);
    }

    public async Task<PaymentRefundResult> RefundPaymentAsync(string transactionId, decimal amount, string reason, CancellationToken ct = default)
    {
        _logger.LogWarning("Executing COMPENSATING REFUND for TxId: {TxId}, Amount: {Amount:C}, Reason: {Reason}",
            transactionId, amount, reason);

        await Task.Delay(20, ct);

        var refundId = $"REF-{Guid.NewGuid():N}"[..18].ToUpperInvariant();
        RefundLog.Add((transactionId, amount, reason));

        _logger.LogInformation("Compensating refund completed. RefundId: {RefundId}", refundId);
        return new PaymentRefundResult(true, refundId);
    }
}
