using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NATS.Client.Core;
using HoReCa.Contracts.Events;
using HoReCa.FiscalService.Data;

namespace HoReCa.FiscalService.Services;

public interface ICheckoutSagaOrchestrator
{
    Task<CheckoutSagaResult> ExecuteSagaAsync(CheckoutSagaRequest request, CancellationToken ct = default);
    Task<CheckoutSagaResult?> GetSagaStateAsync(Guid sagaId, CancellationToken ct = default);
    Task<IReadOnlyList<CheckoutSagaResult>> GetSagasByOrderAsync(Guid orderId, CancellationToken ct = default);
}

public class CheckoutSagaOrchestrator : ICheckoutSagaOrchestrator
{
    private readonly IPaymentGateway _paymentGateway;
    private readonly IFiscalSimulator _fiscalSimulator;
    private readonly FiscalDbContext _context;
    private readonly IConfiguration _configuration;
    private readonly ILogger<CheckoutSagaOrchestrator> _logger;

    public CheckoutSagaOrchestrator(
        IPaymentGateway paymentGateway,
        IFiscalSimulator fiscalSimulator,
        FiscalDbContext context,
        IConfiguration configuration,
        ILogger<CheckoutSagaOrchestrator> logger)
    {
        _paymentGateway = paymentGateway;
        _fiscalSimulator = fiscalSimulator;
        _context = context;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<CheckoutSagaResult> ExecuteSagaAsync(CheckoutSagaRequest request, CancellationToken ct = default)
    {
        var sagaId = request.SagaId == Guid.Empty ? Guid.NewGuid() : request.SagaId;
        var createdAt = DateTimeOffset.UtcNow;
        var record = new CheckoutSagaRecord
        {
            SagaId = sagaId,
            OrderId = request.OrderId,
            Amount = request.Amount,
            PaymentMethod = request.PaymentMethod,
            Status = CheckoutSagaStatus.Started,
            CreatedAt = createdAt,
            CompletedAt = createdAt
        };

        _context.SagaRecords.Add(record);
        await _context.SaveChangesAsync(ct);

        _logger.LogInformation(">>> SAGA [{SagaId}] STARTED for Order {OrderId}, Amount: {Amount:C}",
            sagaId, request.OrderId, request.Amount);

        // =========================================================================
        // STEP 1: Payment Authorization
        // =========================================================================
        _logger.LogInformation(">>> SAGA [{SagaId}] STEP 1: Authorizing payment...", sagaId);
        var payResult = await _paymentGateway.AuthorizePaymentAsync(request.OrderId, request.Amount, request.PaymentMethod, ct);

        if (!payResult.IsSuccess)
        {
            _logger.LogError(">>> SAGA [{SagaId}] STEP 1 FAILED: {Error}", sagaId, payResult.ErrorMessage);
            record.Status = CheckoutSagaStatus.Failed;
            record.ErrorMessage = payResult.ErrorMessage;
            record.CompletedAt = DateTimeOffset.UtcNow;
            await _context.SaveChangesAsync(ct);

            return MapToResult(record);
        }

        record.Status = CheckoutSagaStatus.PaymentAuthorized;
        record.PaymentTransactionId = payResult.TransactionId;
        await _context.SaveChangesAsync(ct);
        _logger.LogInformation(">>> SAGA [{SagaId}] STEP 1 SUCCESS. TxId: {TxId}", sagaId, payResult.TransactionId);

        // =========================================================================
        // STEP 2: Fiscalization (PRRO) with Automatic Compensation on Failure
        // =========================================================================
        _logger.LogInformation(">>> SAGA [{SagaId}] STEP 2: Registering receipt in DPS PRRO...", sagaId);
        FiscalReceiptResponse fiscalResponse;

        try
        {
            fiscalResponse = await _fiscalSimulator.RegisterReceiptAsync(request, ct);

            if (!fiscalResponse.IsSuccess)
            {
                _logger.LogWarning(">>> SAGA [{SagaId}] STEP 2 REJECTED by PRRO: {Error}. Initiating compensation...",
                    sagaId, fiscalResponse.ErrorMessage);

                return await ExecuteCompensationAsync(record, payResult.TransactionId!, request.Amount,
                    $"PRRO error ({fiscalResponse.ErrorCode}): {fiscalResponse.ErrorMessage}", ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, ">>> SAGA [{SagaId}] STEP 2 EXCEPTION during PRRO call: {Message}. Initiating compensation...",
                sagaId, ex.Message);

            return await ExecuteCompensationAsync(record, payResult.TransactionId!, request.Amount,
                $"PRRO gateway exception/timeout: {ex.Message}", ct);
        }

        record.Status = CheckoutSagaStatus.FiscalReceiptIssued;
        record.FiscalReceiptNumber = fiscalResponse.FiscalNumber;
        record.FiscalCheckUrl = fiscalResponse.VerificationUrl;
        await _context.SaveChangesAsync(ct);
        _logger.LogInformation(">>> SAGA [{SagaId}] STEP 2 SUCCESS. FiscalNumber: {FN}", sagaId, fiscalResponse.FiscalNumber);

        // =========================================================================
        // STEP 3: Stock Deduction (Publish OrderPaidEvent to NATS JetStream)
        // =========================================================================
        _logger.LogInformation(">>> SAGA [{SagaId}] STEP 3: Committing stock deduction & publishing OrderPaidEvent...", sagaId);
        await PublishOrderPaidToNatsAsync(request.OrderId, request.Amount, request.PaymentMethod, payResult.TransactionId!, ct);

        record.Status = CheckoutSagaStatus.Completed;
        record.CompletedAt = DateTimeOffset.UtcNow;
        await _context.SaveChangesAsync(ct);

        _logger.LogInformation(">>> SAGA [{SagaId}] COMPLETED SUCCESSFULLY for Order {OrderId}", sagaId, request.OrderId);
        return MapToResult(record);
    }

    private async Task<CheckoutSagaResult> ExecuteCompensationAsync(
        CheckoutSagaRecord record,
        string transactionId,
        decimal amount,
        string reason,
        CancellationToken ct)
    {
        record.Status = CheckoutSagaStatus.CompensationTriggered;
        record.ErrorMessage = reason;
        await _context.SaveChangesAsync(ct);

        _logger.LogWarning(">>> SAGA [{SagaId}] COMPENSATION TRIGGERED: Refunding transaction {TxId}...",
            record.SagaId, transactionId);

        var refundResult = await _paymentGateway.RefundPaymentAsync(transactionId, amount, reason, ct);

        record.Status = CheckoutSagaStatus.Compensated;
        record.CompensationDetails = $"Refund {(refundResult.IsSuccess ? "COMPLETED" : "FAILED")}: RefundId={refundResult.RefundId}; Reason={reason}";
        record.CompletedAt = DateTimeOffset.UtcNow;
        await _context.SaveChangesAsync(ct);

        _logger.LogInformation(">>> SAGA [{SagaId}] COMPENSATED. RefundId: {RefundId}", record.SagaId, refundResult.RefundId);
        return MapToResult(record);
    }

    private static NatsConnection? _sharedNats;
    private static readonly SemaphoreSlim _natsInitLock = new(1, 1);

    private static async Task<NatsConnection> GetSharedNatsAsync(string natsUrl, CancellationToken ct)
    {
        if (_sharedNats != null && _sharedNats.ConnectionState == NatsConnectionState.Open)
        {
            return _sharedNats;
        }

        await _natsInitLock.WaitAsync(ct);
        try
        {
            if (_sharedNats == null || _sharedNats.ConnectionState != NatsConnectionState.Open)
            {
                var opts = new NatsOpts { Url = natsUrl };
                _sharedNats = new NatsConnection(opts);
                await _sharedNats.ConnectAsync();
            }
            return _sharedNats;
        }
        finally
        {
            _natsInitLock.Release();
        }
    }

    private async Task PublishOrderPaidToNatsAsync(Guid orderId, decimal amount, string paymentMethod, string transactionId, CancellationToken ct)
    {
        var natsUrl = _configuration.GetValue<string>("NATS_URL") ?? "nats://localhost:4222";
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1500));

            var nats = await GetSharedNatsAsync(natsUrl, timeoutCts.Token);

            var evt = new OrderPaidEvent(orderId, amount, paymentMethod, transactionId, DateTimeOffset.UtcNow);
            var json = JsonSerializer.Serialize(evt);
            await nats.PublishAsync("events.OrderPaid", json, cancellationToken: timeoutCts.Token);
            _logger.LogInformation("Published OrderPaidEvent to NATS for Order {OrderId}", orderId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("NATS publish failed in CheckoutSaga (OrderPaidEvent): {Message}", ex.Message);
        }
    }

    public async Task<CheckoutSagaResult?> GetSagaStateAsync(Guid sagaId, CancellationToken ct = default)
    {
        var record = await _context.SagaRecords.FindAsync(new object[] { sagaId }, ct);
        return record == null ? null : MapToResult(record);
    }

    public async Task<IReadOnlyList<CheckoutSagaResult>> GetSagasByOrderAsync(Guid orderId, CancellationToken ct = default)
    {
        var records = await _context.SagaRecords
            .Where(r => r.OrderId == orderId)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(ct);

        return records.Select(MapToResult).ToList();
    }

    private static CheckoutSagaResult MapToResult(CheckoutSagaRecord r)
    {
        return new CheckoutSagaResult(
            SagaId: r.SagaId,
            OrderId: r.OrderId,
            Status: r.Status,
            PaymentTransactionId: r.PaymentTransactionId,
            FiscalReceiptNumber: r.FiscalReceiptNumber,
            FiscalCheckUrl: r.FiscalCheckUrl,
            ErrorMessage: r.ErrorMessage,
            CompensationDetails: r.CompensationDetails,
            CreatedAt: r.CreatedAt,
            CompletedAt: r.CompletedAt
        );
    }
}
