using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using HoReCa.Contracts.Events;
using HoReCa.FiscalService.Data;
using HoReCa.FiscalService.Services;
using Xunit;

namespace HoReCa.UnitTests;

public class CheckoutSagaTests
{
    private FiscalDbContext CreateInMemoryDbContext()
    {
        var options = new DbContextOptionsBuilder<FiscalDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        return new FiscalDbContext(options);
    }

    private IConfiguration CreateTestConfiguration()
    {
        var inMemorySettings = new Dictionary<string, string?>
        {
            {"NATS_URL", "nats://localhost:4222"}
        };

        return new ConfigurationBuilder()
            .AddInMemoryCollection(inMemorySettings)
            .Build();
    }

    [Fact]
    public async Task Test1_HappyPath_CompletesSuccessfully()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var config = CreateTestConfiguration();
        var paymentGateway = new PaymentGatewaySimulator(NullLogger<PaymentGatewaySimulator>.Instance);
        var simulatorOptions = new FiscalSimulatorOptions { SimulateFailure = false, SimulateTimeout = false };
        var fiscalSimulator = new FiscalSimulator(simulatorOptions, NullLogger<FiscalSimulator>.Instance);

        var orchestrator = new CheckoutSagaOrchestrator(
            paymentGateway,
            fiscalSimulator,
            context,
            config,
            NullLogger<CheckoutSagaOrchestrator>.Instance);

        var orderId = Guid.NewGuid();
        var request = new CheckoutSagaRequest(
            SagaId: Guid.NewGuid(),
            OrderId: orderId,
            Amount: 480.00m,
            PaymentMethod: "ApplePay",
            CashierId: "cashier-olena",
            Items: new List<SagaReceiptItemDto>
            {
                new(Guid.NewGuid(), "Craft Burger", 1, 280.00m),
                new(Guid.NewGuid(), "Craft Beer 0.5L", 2, 100.00m)
            }
        );

        // Act
        var result = await orchestrator.ExecuteSagaAsync(request);

        // Assert
        Assert.Equal(CheckoutSagaStatus.Completed, result.Status);
        Assert.NotNull(result.PaymentTransactionId);
        Assert.StartsWith("TX-", result.PaymentTransactionId);

        // PRRO Fiscal Verification
        Assert.NotNull(result.FiscalReceiptNumber);
        Assert.StartsWith("ФН-", result.FiscalReceiptNumber);
        Assert.NotNull(result.FiscalCheckUrl);
        Assert.Contains("cabinet.tax.gov.ua/cashregs/check", result.FiscalCheckUrl);
        Assert.Contains("fn=ФН-", result.FiscalCheckUrl);
        Assert.Contains("mac=", result.FiscalCheckUrl);

        // No refunds should have occurred
        Assert.Empty(paymentGateway.RefundLog);

        // Database record check
        var savedRecord = await context.SagaRecords.FindAsync(result.SagaId);
        Assert.NotNull(savedRecord);
        Assert.Equal(CheckoutSagaStatus.Completed, savedRecord.Status);
    }

    [Fact]
    public async Task Test2_FiscalError_TriggersCompensatingRefund()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var config = CreateTestConfiguration();
        var paymentGateway = new PaymentGatewaySimulator(NullLogger<PaymentGatewaySimulator>.Instance);
        
        // Force PRRO failure
        var simulatorOptions = new FiscalSimulatorOptions { SimulateFailure = true };
        var fiscalSimulator = new FiscalSimulator(simulatorOptions, NullLogger<FiscalSimulator>.Instance);

        var orchestrator = new CheckoutSagaOrchestrator(
            paymentGateway,
            fiscalSimulator,
            context,
            config,
            NullLogger<CheckoutSagaOrchestrator>.Instance);

        var orderId = Guid.NewGuid();
        var request = new CheckoutSagaRequest(
            SagaId: Guid.NewGuid(),
            OrderId: orderId,
            Amount: 350.00m,
            PaymentMethod: "CreditCard",
            CashierId: "cashier-olena",
            Items: new List<SagaReceiptItemDto>
            {
                new(Guid.NewGuid(), "Ribeye Steak", 1, 350.00m)
            }
        );

        // Act
        var result = await orchestrator.ExecuteSagaAsync(request);

        // Assert: Saga must be COMPENSATED
        Assert.Equal(CheckoutSagaStatus.Compensated, result.Status);
        Assert.NotNull(result.PaymentTransactionId);
        Assert.Null(result.FiscalReceiptNumber); // No receipt issued

        // Compensation verification: refund was triggered for the exact amount
        Assert.Single(paymentGateway.RefundLog);
        var refundEntry = paymentGateway.RefundLog[0];
        Assert.Equal(result.PaymentTransactionId, refundEntry.TransactionId);
        Assert.Equal(350.00m, refundEntry.Amount);
        Assert.Contains("PRRO error", refundEntry.Reason);

        Assert.NotNull(result.CompensationDetails);
        Assert.Contains("Refund COMPLETED", result.CompensationDetails);
        Assert.Contains("DPS_ERR_1001", result.ErrorMessage);

        // Database state verified
        var savedRecord = await context.SagaRecords.FindAsync(result.SagaId);
        Assert.NotNull(savedRecord);
        Assert.Equal(CheckoutSagaStatus.Compensated, savedRecord.Status);
    }

    [Fact]
    public async Task Test3_FiscalTimeout_TriggersCompensatingRefund_WithoutBlocking()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var config = CreateTestConfiguration();
        var paymentGateway = new PaymentGatewaySimulator(NullLogger<PaymentGatewaySimulator>.Instance);
        
        // Emulate DPS PRRO Gateway Timeout (504)
        var simulatorOptions = new FiscalSimulatorOptions
        {
            SimulateTimeout = true,
            TimeoutDelayMs = 50 // Short delay for test execution speed
        };
        var fiscalSimulator = new FiscalSimulator(simulatorOptions, NullLogger<FiscalSimulator>.Instance);

        var orchestrator = new CheckoutSagaOrchestrator(
            paymentGateway,
            fiscalSimulator,
            context,
            config,
            NullLogger<CheckoutSagaOrchestrator>.Instance);

        var orderId = Guid.NewGuid();
        var request = new CheckoutSagaRequest(
            SagaId: Guid.NewGuid(),
            OrderId: orderId,
            Amount: 720.00m,
            PaymentMethod: "CashlessTerminal",
            CashierId: "cashier-alex",
            Items: new List<SagaReceiptItemDto>
            {
                new(Guid.NewGuid(), "Tasting Set", 1, 720.00m)
            }
        );

        // Act
        var result = await orchestrator.ExecuteSagaAsync(request);

        // Assert: Saga must recover and compensate on timeout
        Assert.Equal(CheckoutSagaStatus.Compensated, result.Status);
        Assert.NotNull(result.PaymentTransactionId);

        // Compensation refund verified
        Assert.Single(paymentGateway.RefundLog);
        var refundEntry = paymentGateway.RefundLog[0];
        Assert.Equal(result.PaymentTransactionId, refundEntry.TransactionId);
        Assert.Equal(720.00m, refundEntry.Amount);
        Assert.Contains("Timeout", refundEntry.Reason);

        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("DPS Fiscal Gateway Timeout", result.ErrorMessage);

        var savedRecord = await context.SagaRecords.FindAsync(result.SagaId);
        Assert.NotNull(savedRecord);
        Assert.Equal(CheckoutSagaStatus.Compensated, savedRecord.Status);
    }
}
