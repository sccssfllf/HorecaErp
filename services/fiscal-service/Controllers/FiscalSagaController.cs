using Microsoft.AspNetCore.Mvc;
using HoReCa.Contracts.Events;
using HoReCa.FiscalService.Services;

namespace HoReCa.FiscalService.Controllers;

[ApiController]
[Route("api/fiscal")]
public class FiscalSagaController : ControllerBase
{
    private readonly ICheckoutSagaOrchestrator _sagaOrchestrator;
    private readonly FiscalSimulatorOptions _simulatorOptions;
    private readonly ILogger<FiscalSagaController> _logger;

    public FiscalSagaController(
        ICheckoutSagaOrchestrator sagaOrchestrator,
        FiscalSimulatorOptions simulatorOptions,
        ILogger<FiscalSagaController> logger)
    {
        _sagaOrchestrator = sagaOrchestrator;
        _simulatorOptions = simulatorOptions;
        _logger = logger;
    }

    [HttpPost("checkout")]
    public async Task<ActionResult<CheckoutSagaResult>> ExecuteCheckout(
        [FromBody] CheckoutSagaRequest request,
        CancellationToken ct)
    {
        var result = await _sagaOrchestrator.ExecuteSagaAsync(request, ct);

        if (result.Status == CheckoutSagaStatus.Completed)
        {
            return Ok(result);
        }
        else if (result.Status == CheckoutSagaStatus.Compensated)
        {
            return StatusCode(StatusCodes.Status422UnprocessableEntity, result);
        }
        else
        {
            return BadRequest(result);
        }
    }

    [HttpGet("sagas/{sagaId:guid}")]
    public async Task<ActionResult<CheckoutSagaResult>> GetSaga(Guid sagaId, CancellationToken ct)
    {
        var result = await _sagaOrchestrator.GetSagaStateAsync(sagaId, ct);
        if (result == null)
        {
            return NotFound($"Saga '{sagaId}' not found.");
        }
        return Ok(result);
    }

    [HttpGet("sagas/order/{orderId:guid}")]
    public async Task<ActionResult<IReadOnlyList<CheckoutSagaResult>>> GetSagasByOrder(Guid orderId, CancellationToken ct)
    {
        var results = await _sagaOrchestrator.GetSagasByOrderAsync(orderId, ct);
        return Ok(results);
    }

    [HttpPost("configure-simulator")]
    public ActionResult ConfigureSimulator([FromBody] ConfigureSimulatorRequest req)
    {
        if (req.SimulateFailure.HasValue) _simulatorOptions.SimulateFailure = req.SimulateFailure.Value;
        if (req.FailureRatePercent.HasValue) _simulatorOptions.FailureRatePercent = req.FailureRatePercent.Value;
        if (req.SimulateTimeout.HasValue) _simulatorOptions.SimulateTimeout = req.SimulateTimeout.Value;
        if (req.TimeoutDelayMs.HasValue) _simulatorOptions.TimeoutDelayMs = req.TimeoutDelayMs.Value;

        _logger.LogInformation("PRRO Simulator reconfigured: Failure={Failure}, Rate={Rate}%, Timeout={Timeout}",
            _simulatorOptions.SimulateFailure, _simulatorOptions.FailureRatePercent, _simulatorOptions.SimulateTimeout);

        return Ok(_simulatorOptions);
    }
}

public record ConfigureSimulatorRequest(
    bool? SimulateFailure,
    double? FailureRatePercent,
    bool? SimulateTimeout,
    int? TimeoutDelayMs
);
