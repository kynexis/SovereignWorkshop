using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Illuminator.Models;
using SovereignWorkshop.Illuminator.Services;

namespace SovereignWorkshop.Illuminator.Controllers;

[ApiController]
[Route("api/v1/[controller]")]
public class IlluminatorController : ControllerBase
{
    private readonly ILogger<IlluminatorController> _logger;
    private readonly IIlluminatorService _illuminatorService;
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _configuration;

    public IlluminatorController(
        ILogger<IlluminatorController> logger,
        IIlluminatorService illuminatorService,
        IWebHostEnvironment env,
        IConfiguration configuration)
    {
        _logger = logger;
        _illuminatorService = illuminatorService;
        _env = env;
        _configuration = configuration;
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
    
    // NEW: Upload endpoint for attachments. Accepts multipart/form-data with field "file".
    // Returns JSON { "fileUrl": "<public-url>" } on success.
    [HttpPost("upload")]
    [RequestSizeLimit(50_000_000)] // adjust limit as appropriate
    public async Task<IActionResult> Upload(IFormFile? file, CancellationToken ct)
    {
        if (file == null || file.Length == 0)
        {
            return BadRequest("A non-empty file is required in form field 'file'.");
        }

        try
        {
            // Ensure wwwroot/uploads exists
            var uploadsFolder = Path.Combine(_env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"), "uploads");
            Directory.CreateDirectory(uploadsFolder);

            // Generate a safe, unique file name
            var safeFileName = Path.GetFileNameWithoutExtension(file.FileName);
            var extension = Path.GetExtension(file.FileName);
            var uniqueName = $"{safeFileName}_{Guid.NewGuid():N}{extension}";
            var fullPath = Path.Combine(uploadsFolder, uniqueName);

            // Save file to disk
            await using (var fs = System.IO.File.Create(fullPath))
            {
                await file.CopyToAsync(fs, ct).ConfigureAwait(false);
            }

            // Determine base URL to serve the file from.
            // Prefer configured base URL but fall back to request scheme/host if not set.
            var configuredBase = _configuration["Illuminator:BaseUrl"];
            string baseUrl;
            if (!string.IsNullOrWhiteSpace(configuredBase))
            {
                baseUrl = configuredBase.TrimEnd('/');
            }
            else
            {
                baseUrl = $"{Request.Scheme}://{Request.Host.Value}";
            }

            var fileUrl = $"{baseUrl}/uploads/{Uri.EscapeDataString(uniqueName)}";

            _logger.LogInformation("Uploaded file saved to {FullPath} and served at {FileUrl}", fullPath, fileUrl);

            return Ok(new { fileUrl });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to upload file to Illuminator.");
            return StatusCode(500, "Failed to upload file.");
        }
    }
}
