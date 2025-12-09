using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Illuminator.Models;
using SovereignWorkshop.Illuminator.Services;

namespace SovereignWorkshop.Illuminator.Controllers;

[ApiController]
[Route("api/v1/[controller]")]
public class DescribeController : ControllerBase
{
    private readonly ILogger<DescribeController> _logger;
    private readonly IIlluminatorService _illuminatorService;

    public DescribeController(ILogger<DescribeController> logger, IIlluminatorService illuminatorService)
    {
        _logger = logger;
        _illuminatorService = illuminatorService;
    }

    [HttpPost]
    public async Task<IActionResult> Post([FromBody] DescribeRequest request)
    {
        if (request?.FileUrl == null || !Uri.TryCreate(request.FileUrl, UriKind.Absolute, out _))
        {
            return BadRequest("A valid 'fileUrl' is required.");
        }

        try
        {
            var description = await _illuminatorService.DescribeImageFromUrlAsync(request.FileUrl);

            if (string.IsNullOrEmpty(description))
            {
                return StatusCode(500, "Failed to generate image description.");
            }

            // The client expects a JSON object with the description.
            return Ok(new { description });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error describing image from URL: {FileUrl}", request.FileUrl);
            return StatusCode(500, "Internal server error during image description.");
        }
    }
}
