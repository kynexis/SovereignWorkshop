using SovereignWorkshop.Chat.Configuration;
using SovereignWorkshop.Chat.Storage;
using SovereignWorkshopServer.Configuration;
using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Storage;
using SovereignWorkshopServer.Models.Internal;

namespace SovereignWorkshopServer.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AttachmentsController : ControllerBase
{
    private readonly AttachmentsOptions _opts;
    private readonly IAttachmentStore _store;
    private readonly ISessionRepository _sessionRepo;

    public AttachmentsController(AttachmentsOptions opts, IAttachmentStore store, ISessionRepository sessionRepo)
    {
        _opts = opts;
        _store = store;
        _sessionRepo = sessionRepo;
    }

    [HttpPost]
    public async Task<IActionResult> Upload(IFormFile file, [FromQuery] Guid? sessionId)
    {
        if (file == null || file.Length == 0)
            return BadRequest("No file provided.");

        if (file.Length > _opts.MaxSizeBytes)
            return BadRequest("File too large.");

        // Ensure session exists before saving attachment
        if (!sessionId.HasValue || await _sessionRepo.GetByIdAsync(sessionId.Value) == null)
        {
            var newSession = await _sessionRepo.CreateAsync(new SessionInternalDto
            {
                Id = sessionId ?? Guid.NewGuid(),
                Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
                CreatedUtc = DateTime.UtcNow
            });
            sessionId = newSession.Id;
        }

        // Convert file to base64 data URI
        string base64Data;
        await using (var ms = new MemoryStream())
        {
            await file.CopyToAsync(ms);
            var bytes = ms.ToArray();
            base64Data = $"data:{file.ContentType};base64,{Convert.ToBase64String(bytes)}";
        }

        var metadata = await _store.SaveAttachmentAsync(base64Data, file.FileName, file.ContentType, sessionId);

        // Build response DTO with optional download URL if static serving is enabled
        string? downloadUrl = null;
        if (_opts.ServeFilesFromStatic)
        {
            if (Request != null && Request.Host.HasValue)
            {
                downloadUrl = $"{Request.Scheme}://{Request.Host}/Attachments/{Uri.EscapeDataString(metadata.RelativePath)}";
            }
            else
            {
                downloadUrl = $"/Attachments/{Uri.EscapeDataString(metadata.RelativePath)}";
            }
        }

        return Ok(new
        {
            Id = metadata.Id,
            FileName = metadata.FileName,
            Size = metadata.Size,
            ContentType = metadata.ContentType,
            DownloadUrl = downloadUrl,
            SessionId = sessionId // Also return the session ID
        });
    }
    
    // --- list all uploaded attachments (convenience for testing) ---
    [HttpGet]
    public IActionResult List()
    {
        try
        {
            var items = _store.List()
                .Select(m => new
                {
                    Id = m.Id,
                    FileName = m.FileName,
                    ContentType = m.ContentType,
                    Size = m.Size,
                    // If static serving is enabled, expose the same DownloadUrl shape as Upload does
                    DownloadUrl = _opts.ServeFilesFromStatic
                        ? $"{Request?.Scheme ?? "http"}://{Request?.Host.Value ?? "localhost"}/Attachments/{Uri.EscapeDataString(m.RelativePath)}"
                        : null
                })
                .ToList();

            return Ok(items);
        }
        catch (Exception ex)
        {
            // don't leak internal errors to the caller — log and return 500
            Console.WriteLine($"List attachments failed: {ex.Message}");
            return StatusCode(500, new { error = "Failed to list attachments" });
        }
    }

    [HttpGet("{id}")]
    public IActionResult Download(string id)
    {
        // Use the metadata store for lookup rather than file globbing.
        var meta = _store.Get(id);
        if (meta == null) return NotFound();

        var path = Path.Combine(_opts.BasePath, meta.RelativePath);
        if (!System.IO.File.Exists(path)) return NotFound();

        var content = System.IO.File.OpenRead(path);
        return File(content, meta.ContentType ?? "application/octet-stream", meta.FileName);
    }
}