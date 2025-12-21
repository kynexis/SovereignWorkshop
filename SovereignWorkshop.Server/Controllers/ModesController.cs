using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Server.Services;

namespace SovereignWorkshop.Server.Controllers
{
    [ApiController]
    [Route("api/v1/[controller]")]
    public class ModesController : ControllerBase
    {
        private readonly WorkshopModeService _workshopModeService;
        private readonly ILogger<ModesController> _logger;

        public ModesController(WorkshopModeService workshopModeService, ILogger<ModesController> logger)
        {
            _workshopModeService = workshopModeService;
            _logger = logger;
        }

        [HttpGet]
        public IActionResult GetMode()
        {
            return Ok(new { mode = _workshopModeService.CurrentMode.ToString() });
        }

        public record SetModeRequest(string Mode);

        [HttpPost]
        public IActionResult SetMode([FromBody] SetModeRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Mode))
                return BadRequest("Mode is required.");

            if (!Enum.TryParse<WorkshopMode>(request.Mode, ignoreCase: true, out var parsed))
                return BadRequest("Unknown mode.");

            _workshopModeService.SetMode(parsed);
            _logger.LogInformation("Mode set to {Mode}", parsed);
            return Ok(new { mode = parsed.ToString() });
        }
    }
}