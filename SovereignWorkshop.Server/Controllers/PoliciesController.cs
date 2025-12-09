using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Server.Policies;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/admin/policies")]
public class PoliciesController : ControllerBase
{
    private readonly ToolExecutionPolicyProvider _provider;

    public PoliciesController(ToolExecutionPolicyProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    [HttpGet("tool/circuit")]
    public IActionResult GetToolCircuitState()
    {
        var cb = _provider.CircuitBreakerPolicy;
        var state = new
        {
            CircuitState = cb.CircuitState.ToString(),
            LastException = cb.LastException?.Message,
            // You can add more fields if you store them in onBreak/onReset hooks
        };
        return Ok(state);
    }
}