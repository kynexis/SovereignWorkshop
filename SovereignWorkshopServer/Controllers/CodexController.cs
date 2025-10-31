using Microsoft.AspNetCore.Mvc;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models.Requests;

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

        if (request.Dimension <= 0)
        {
            return BadRequest("Dimension must be a positive integer.");
        }

        using var reader = new StreamReader(request.File.OpenReadStream());
        var content = await reader.ReadToEndAsync();
        
        // Pass the requested dimension through to the embedding logic
        await _codexService.EmbedDocumentAsync(request.CollectionName, request.File.FileName, content, request.Dimension, CancellationToken.None);

        return Ok(new { message = $"File embedded successfully into collection '{request.CollectionName}'." });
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
