using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Core.Configuration;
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
    private readonly AttachmentsOptions _attachmentOptions;

    public IlluminatorController(
        ILogger<IlluminatorController> logger,
        IIlluminatorService illuminatorService,
        IWebHostEnvironment env,
        IConfiguration configuration, AttachmentsOptions attachmentOptions)
    {
        _logger = logger;
        _illuminatorService = illuminatorService;
        _env = env;
        _configuration = configuration;
        _attachmentOptions = attachmentOptions;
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

    // Upload endpoint for attachments. Accepts multipart/form-data with field "file".
    // Returns JSON { "fileUrl": "<public-url>" } on success.
    [HttpPost("upload")]
    public async Task<IActionResult> Upload(IFormFile? file, CancellationToken ct)
    {
        if (file == null || file.Length == 0)
        {
            return BadRequest("A non-empty file is required in form field 'file'.");
        }

        // Validate file size (per-file)
        var maxBytes = _attachmentOptions.MaxSizeBytes;
        if (file.Length > maxBytes)
        {
            _logger.LogWarning("Rejected upload due to size {FileSize} bytes > MaxSizeBytes {MaxBytes}", file.Length,
                maxBytes);
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                $"File size exceeds the configured limit of {maxBytes} bytes.");
        }

        // Allowed mapping for media types -> extensions (kept in sync with AttachmentProcessor)
        var allowedMediaTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["image/jpeg"] = ".jpg",
            ["image/png"] = ".png",
            ["image/gif"] = ".gif",
            ["image/bmp"] = ".bmp",
            ["image/webp"] = ".webp",
            ["application/pdf"] = ".pdf",
            ["text/plain"] = ".txt",
            ["text/html"] = ".html",
            ["application/json"] = ".json"
        };

        // Validate content type
        var contentType = file.ContentType ?? string.Empty;
        if (!allowedMediaTypes.ContainsKey(contentType))
        {
            _logger.LogWarning("Rejected upload due to disallowed content type: {ContentType}", contentType);
            return BadRequest("Disallowed file type.");
        }

        // Validate extension matches expected extension for content type
        var providedExt = Path.GetExtension(file.FileName ?? string.Empty).ToLowerInvariant();
        var expectedExt = allowedMediaTypes[contentType].ToLowerInvariant();
        if (!string.Equals(providedExt, expectedExt, StringComparison.OrdinalIgnoreCase))
        {
            // allow some leniency: if providedExt is empty, still accept but normalize filename to expected ext
            if (!string.IsNullOrWhiteSpace(providedExt))
            {
                _logger.LogWarning(
                    "Rejected upload due to extension mismatch: provided {ProvidedExt} expected {ExpectedExt} for content-type {ContentType}",
                    providedExt, expectedExt, contentType);
                return BadRequest("File extension does not match content type.");
            }
        }

        try
        {
            // Ensure wwwroot/uploads exists
            var uploadsFolder =
                Path.Combine(_env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"), "uploads");
            Directory.CreateDirectory(uploadsFolder);

            // Generate a safe, unique file name and ensure expected extension
            var safeFileName = Path.GetFileNameWithoutExtension(file.FileName);
            var extension = expectedExt; // normalized extension according to content type
            var uniqueName = $"{safeFileName}_{Guid.NewGuid():N}{extension}";
            var fullPath = Path.Combine(uploadsFolder, uniqueName);

            // Save file to disk
            await using (var fs = System.IO.File.Create(fullPath))
            {
                await file.CopyToAsync(fs, ct).ConfigureAwait(false);
            }

            // Determine base URL to serve the file from.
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