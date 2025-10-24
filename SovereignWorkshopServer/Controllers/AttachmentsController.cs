using SovereignWorkshopServer.Configuration;
using SovereignWorkshopServer.Storage;

namespace SovereignWorkshopServer.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AttachmentsController : ControllerBase
{
    private readonly AttachmentsOptions _opts;
    private readonly IAttachmentStore _store;

    public AttachmentsController(AttachmentsOptions opts, IAttachmentStore store)
    {
        _opts = opts;
        _store = store;
    }

    [HttpPost]
    public async Task<IActionResult> Upload(IFormFile file, [FromQuery] Guid? sessionId)
    {
        if (file == null || file.Length == 0)
            return BadRequest("No file provided.");

        if (file.Length > _opts.MaxSizeBytes)
            return BadRequest("File too large.");

        var fileId = Guid.NewGuid().ToString("N");
        var safeName = Path.GetFileName(file.FileName);
        var destFile = Path.Combine(_opts.BasePath, fileId + "_" + safeName);

        await using var fs = new FileStream(destFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await file.CopyToAsync(fs);

        // Register metadata in the in-memory store so we can look up by id deterministically.
        var relativePath = Path.GetFileName(destFile); // stored filename under BasePath
        var metadata = _store.Add(fileId, safeName, file.ContentType ?? "application/octet-stream", relativePath, file.Length, sessionId);

        // Build response DTO with optional download URL if static serving is enabled
        string? downloadUrl = null;
        if (_opts.ServeFilesFromStatic)
        {
            // Note: Request can be null in some test contexts; guard defensively.
            if (Request != null && Request.Host.HasValue)
            {
                // Construct URL: {scheme}://{host}/Attachments/{relativePath}
                downloadUrl = $"{Request.Scheme}://{Request.Host}/Attachments/{Uri.EscapeDataString(relativePath)}";
            }
            else
            {
                // Fallback to relative path if scheme/host not available
                downloadUrl = $"/Attachments/{Uri.EscapeDataString(relativePath)}";
            }
        }

        // Return the attachment metadata including id and filename (and download url if available)
        return Ok(new
        {
            Id = metadata.Id,
            FileName = metadata.FileName,
            Size = metadata.Size,
            ContentType = metadata.ContentType,
            DownloadUrl = downloadUrl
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