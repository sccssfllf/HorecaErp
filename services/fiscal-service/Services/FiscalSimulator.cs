using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using HoReCa.Contracts.Events;

namespace HoReCa.FiscalService.Services;

public record FiscalReceiptResponse(
    string FiscalNumber,
    DateTimeOffset RegisteredAt,
    decimal TotalAmount,
    decimal TotalVat,
    decimal TotalExcise,
    string MacSignature,
    string VerificationUrl,
    bool IsSuccess,
    string? ErrorCode = null,
    string? ErrorMessage = null
);

public class FiscalSimulatorOptions
{
    public bool SimulateFailure { get; set; }
    public double FailureRatePercent { get; set; }
    public bool SimulateTimeout { get; set; }
    public int TimeoutDelayMs { get; set; } = 2000;
    public int MinDelayMs { get; set; } = 10;
    public int MaxDelayMs { get; set; } = 50;
    public decimal DefaultExciseRate { get; set; } = 0.05m;
}

public interface IFiscalSimulator
{
    Task<FiscalReceiptResponse> RegisterReceiptAsync(CheckoutSagaRequest request, CancellationToken ct = default);
}

public class FiscalSimulator : IFiscalSimulator
{
    private readonly FiscalSimulatorOptions _options;
    private readonly ILogger<FiscalSimulator> _logger;
    private static readonly Random _random = new();

    public FiscalSimulator(FiscalSimulatorOptions options, ILogger<FiscalSimulator> logger)
    {
        _options = options;
        _logger = logger;
    }

    public async Task<FiscalReceiptResponse> RegisterReceiptAsync(CheckoutSagaRequest request, CancellationToken ct = default)
    {
        _logger.LogInformation("Processing fiscal registration for OrderId {OrderId}, Amount: {Amount:C}",
            request.OrderId, request.Amount);

        // 1. Check Timeout Simulation
        if (_options.SimulateTimeout)
        {
            _logger.LogWarning("Simulating DPS PRRO Gateway Timeout ({Delay} ms)...", _options.TimeoutDelayMs);
            await Task.Delay(_options.TimeoutDelayMs, ct);
            throw new TimeoutException($"DPS Fiscal Gateway Timeout (504): Host 'tax.gov.ua' did not respond within {_options.TimeoutDelayMs} ms.");
        }

        // Delay emulation (simulating network roundtrip to State Tax Service of Ukraine)
        var delay = _random.Next(Math.Max(0, _options.MinDelayMs), Math.Max(_options.MinDelayMs + 1, _options.MaxDelayMs));
        if (delay > 0)
        {
            await Task.Delay(delay, ct);
        }

        // 2. Check Force Failure
        if (_options.SimulateFailure)
        {
            _logger.LogError("Simulated force failure activated for fiscal registration.");
            return new FiscalReceiptResponse(
                FiscalNumber: string.Empty,
                RegisteredAt: DateTimeOffset.UtcNow,
                TotalAmount: request.Amount,
                TotalVat: 0,
                TotalExcise: 0,
                MacSignature: string.Empty,
                VerificationUrl: string.Empty,
                IsSuccess: false,
                ErrorCode: "DPS_ERR_1001",
                ErrorMessage: "Фіскальний сервер ДПС відхилив чек: помилка сертифіката касира."
            );
        }

        // 3. Check Random Failure Rate
        if (_options.FailureRatePercent > 0 && _random.NextDouble() * 100.0 < _options.FailureRatePercent)
        {
            _logger.LogError("Random fiscal failure simulated ({Percent}%)", _options.FailureRatePercent);
            return new FiscalReceiptResponse(
                FiscalNumber: string.Empty,
                RegisteredAt: DateTimeOffset.UtcNow,
                TotalAmount: request.Amount,
                TotalVat: 0,
                TotalExcise: 0,
                MacSignature: string.Empty,
                VerificationUrl: string.Empty,
                IsSuccess: false,
                ErrorCode: "DPS_NET_FAIL",
                ErrorMessage: "Нестійке з'єднання з центральним шлюзом ДПС України."
            );
        }

        // 4. Generate Standard Compliant Fiscal Number: ФН-YYYYMMDD-XXXXXX
        var now = DateTimeOffset.UtcNow;
        var seqNumber = _random.Next(100000, 999999);
        var fiscalNumber = $"ФН-{now:yyyyMMdd}-{seqNumber}";

        // 5. Calculate VAT (20%) and Excise (5% if applicable)
        var totalAmount = request.Amount;
        var totalVat = Math.Round(totalAmount * 0.20m / 1.20m, 2);
        var totalExcise = request.Items.Any(i => i.Name.Contains("Beer", StringComparison.OrdinalIgnoreCase) ||
                                                 i.Name.Contains("Wine", StringComparison.OrdinalIgnoreCase) ||
                                                 i.Name.Contains("Cocktail", StringComparison.OrdinalIgnoreCase))
            ? Math.Round(totalAmount * _options.DefaultExciseRate, 2)
            : 0m;

        // 6. Generate Digital Signature (MAC) via SHA-256
        var macPayload = $"{fiscalNumber}|{now:O}|{totalAmount:F2}|{totalVat:F2}|{request.CashierId}";
        using var sha256 = SHA256.Create();
        var hashBytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(macPayload));
        var macSignature = Convert.ToHexString(hashBytes)[..16]; // 16-hex MAC snippet

        // 7. Generate Official Verification URL
        var sumStr = totalAmount.ToString("F2", CultureInfo.InvariantCulture);
        var dateStr = now.ToString("yyyyMMdd_HHmmss");
        var verificationUrl = $"https://cabinet.tax.gov.ua/cashregs/check?fn={fiscalNumber}&date={dateStr}&sum={sumStr}&mac={macSignature}";

        _logger.LogInformation("Receipt successfully fiscalized: {FiscalNumber}, MAC: {Mac}", fiscalNumber, macSignature);

        return new FiscalReceiptResponse(
            FiscalNumber: fiscalNumber,
            RegisteredAt: now,
            TotalAmount: totalAmount,
            TotalVat: totalVat,
            TotalExcise: totalExcise,
            MacSignature: macSignature,
            VerificationUrl: verificationUrl,
            IsSuccess: true
        );
    }
}
