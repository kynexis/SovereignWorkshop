using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Illuminator.Models;
using SovereignWorkshop.Illuminator.Services;

namespace SovereignWorkshop.Illuminator.Controllers;

[ApiController]
[Route("api/v1")]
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

    [HttpPost("describe")]
    public async Task<IActionResult> Post([FromBody] DescribeRequest request)
    {
        if (request?.FileUrl == null)
        {
            return BadRequest("A valid 'fileUrl' is required.");
        }

        // Accept either:
        //  - a well-formed absolute URI (http/https/file)
        //  - OR a rooted local filesystem path (e.g. "C:\...\file.png" or "/var/.../file.png")
        var isValidUri = Uri.TryCreate(request.FileUrl, UriKind.Absolute, out var parsedUri);
        var isRootedPath = Path.IsPathRooted(request.FileUrl);

        if (!isValidUri && !isRootedPath)
        {
            return BadRequest("The 'fileUrl' must be an absolute URL (http/https/file) or an absolute local path.");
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

        // Allowed mapping for media types -> list of possible extensions (more tolerant)
        var allowedMediaTypes = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["image/jpeg"] = new[] { ".jpg", ".jpeg" },
            ["image/png"] = new[] { ".png" },
            ["image/gif"] = new[] { ".gif" },
            ["image/bmp"] = new[] { ".bmp" },
            ["image/webp"] = new[] { ".webp" },
            ["application/pdf"] = new[] { ".pdf" },
            ["text/plain"] = new[] { ".txt" },
            ["text/markdown"] = new[] { ".md" },
            ["text/html"] = new[] { ".html" },
            ["application/json"] = new[] { ".json" }
        };

        // Validate content type
        var contentType = file.ContentType ?? string.Empty;
        // Normalize some common synonyms
        if (string.Equals(contentType, "image/jpg", StringComparison.OrdinalIgnoreCase))
        {
            contentType = "image/jpeg";
        }

        _logger.LogDebug("Incoming upload: FileName={FileName}, ContentType={ContentType}, Length={Length}",
            file.FileName, contentType, file.Length);

        // Validate extension matches one of the allowed extensions for the content type.
        var providedExt = Path.GetExtension(file.FileName ?? string.Empty).ToLowerInvariant();
        var allowedExts = allowedMediaTypes[contentType].Select(e => e.ToLowerInvariant()).ToArray();
        if (!string.IsNullOrEmpty(providedExt))
        {
            if (!allowedExts.Contains(providedExt, StringComparer.OrdinalIgnoreCase))
            {
                _logger.LogWarning(
                    "Rejected upload due to extension mismatch: provided {ProvidedExt} allowed {AllowedExts} for content-type {ContentType}",
                    providedExt, string.Join(", ", allowedExts), contentType);
                return BadRequest("File extension does not match content type.");
            }
        }
        else
        {
            // no provided ext — we'll normalize the saved filename later to the first allowed extension
            _logger.LogDebug("No extension provided on upload filename; the server will normalize to {Ext}",
                allowedExts.First());
        }

        try
        {
            // Ensure wwwroot/uploads exists
            var uploadsFolder =
                Path.Combine(_env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"), "uploads");
            Directory.CreateDirectory(uploadsFolder);

            // Generate a safe, unique file name and ensure expected extension
            var safeFileName = Path.GetFileNameWithoutExtension(file.FileName);
            // Prefer the original provided extension if it's present and allowed; otherwise use the canonical allowed extension.
            var chosenExt = !string.IsNullOrEmpty(providedExt) &&
                            allowedExts.Contains(providedExt, StringComparer.OrdinalIgnoreCase)
                ? providedExt
                : (allowedExts.FirstOrDefault() ?? ".bin");

            // Make sure the safeFileName is not empty (fallback to "file")
            if (string.IsNullOrWhiteSpace(safeFileName))
            {
                safeFileName = "file";
            }

            var uniqueName = $"{safeFileName}_{Guid.NewGuid():N}{chosenExt}";
            _logger.LogDebug("Saving uploaded file as {UniqueName} (providedExt={ProvidedExt}, chosenExt={ChosenExt})",
                uniqueName, providedExt, chosenExt);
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