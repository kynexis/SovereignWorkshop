using Microsoft.AspNetCore.Mvc;
using SovereignWorkshopServer.Services;
using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Controllers;

[ApiController]
[Route("api/[controller]")]
public class CodexController : ControllerBase
{
    private readonly ICodexService _codexService;
    private readonly ILogger<CodexController> _logger;

    public CodexController(ICodexService codexService, ILogger<CodexController> logger)
    {
        _codexService = codexService;
        _logger = logger;
    }

    [HttpPost("upload") ]
    public async Task<IActionResult> Upload([FromForm] CodexUploadRequest request)
    {
        if (request.File == null || request.File.Length == 0)
        {
            return BadRequest("File is required.");
        }

        if (string.IsNullOrWhiteSpace(request.CollectionName))
        {
            return BadRequest("Collection name is required.");
        }

        using var reader = new StreamReader(request.File.OpenReadStream());
        var content = await reader.ReadToEndAsync();

        await _codexService.EmbedDocumentAsync(request.CollectionName, request.File.FileName, content, CancellationToken.None);

        return Ok(new { message = $"File embedded successfully into collection '{request.CollectionName}'." });
    }

    [Obsolete("This endpoint is session-bound and will be removed. Use the new /api/codex/upload endpoint instead.")]
    [HttpPost("{sessionId}")]
    public async Task<IActionResult> UploadCodex(Guid sessionId, IFormFile file, CancellationToken ct)
    {
        if (file == null || file.Length == 0)
        {
            return BadRequest("No file uploaded.");
        }

        if (sessionId == Guid.Empty)
        {
            return BadRequest("Invalid Session ID.");
        }

        try
        {
            using var reader = new StreamReader(file.OpenReadStream());
            var content = await reader.ReadToEndAsync();

        // For now, we'll use the session ID as the collection name, maintaining the old behavior for this endpoint.
        // TODO: A more advanced implementation would allow the user to specify a collection name.
        var collectionName = sessionId.ToString();

        var result = await _codexService.SaveAndEmbedCodexAsync(sessionId, collectionName, file.FileName, content, CancellationToken.None);

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error uploading codex for session {SessionId}", sessionId);
            return StatusCode(500, new { error = "Error uploading codex", details = ex.Message });
        }
    }

    [HttpGet("{sessionId}")]
    public async Task<IActionResult> GetCodex(Guid sessionId, CancellationToken ct)
    {
        if (sessionId == Guid.Empty)
        {
            return BadRequest("Invalid Session ID.");
        }

        try
        {
            var codex = await _codexService.GetCodexBySessionIdAsync(sessionId, ct);
            if (codex == null)
            {
                return NotFound($"Codex not found for session {sessionId}");
            }
            return Ok(codex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving codex for session {SessionId}", sessionId);
            return StatusCode(500, new { error = "Error retrieving codex", details = ex.Message });
        }
    }
}
