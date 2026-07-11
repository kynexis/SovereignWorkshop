using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Core.Models.RAG;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Weaver;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/[controller]")]
public class DiagnosticsController : ControllerBase
{
    private readonly IDiagnosticsService _diagnosticsService;
    private readonly IBackgroundTaskQueue _queue;
    private readonly ApplicationDbContext _db;
    private readonly IHostEnvironment _env;
    private readonly ILibrarianClient? _librarianClient;
    private readonly ILogger<DiagnosticsController> _logger;
    private readonly LlmSettings _llmSettings;
    private readonly IConfiguration _cfg;


    public DiagnosticsController(IDiagnosticsService diagnosticsService, IBackgroundTaskQueue queue,
        ApplicationDbContext db, IHostEnvironment env, IServiceProvider serviceProvider,
        ILogger<DiagnosticsController> logger, LlmSettings llmSettings, IConfiguration cfg)

    {
        _diagnosticsService = diagnosticsService;
        _queue = queue;
        _db = db;
        _env = env;
        _librarianClient = serviceProvider.GetService(typeof(ILibrarianClient)) as ILibrarianClient;
        _logger = logger;
        _llmSettings = llmSettings;
        _cfg = cfg ?? throw new ArgumentNullException(nameof(cfg));
    }


    [HttpGet("llm-settings")]
    public IActionResult GetLlmSettings()
    {
        string? activeModelName = null;
        if (_llmSettings.UseLocalLlm)
        {
            activeModelName = _cfg.GetValue<string?>("LlamaServer:Local:ChatModel")
                              ?? _cfg.GetValue<string?>("LlamaServer:Local:Model")
                              ?? "Unknown";
        }
        else
        {
            activeModelName = _cfg.GetValue<string?>("LlamaServer:Archivist:LibrarianModel")
                              ?? "Unknown";
        }

        return Ok(new
        {
            UseLocalLlm = _llmSettings.UseLocalLlm,
            ActiveModelName = activeModelName ?? "Unknown"
        });
    }

    [HttpGet("llm-diagnostics")]
    public IActionResult GetLlmDiagnostics()
    {
        var client = HttpContext.RequestServices.GetService(typeof(ILLMClient)) as ILLMClient;
        var adapterType = client?.GetType().Name ?? "None";

        return Ok(new
        {
            AdapterType = adapterType,
            UseLocalLlm = _llmSettings.UseLocalLlm
        });
    }

    [HttpGet("latest-rag-operation")]
    public IActionResult GetLatestRagOperation()
    {
        var details = _diagnosticsService.GetLatestRagOperation();
        if (details == null)
        {
            return NotFound("No RAG operation has been recorded yet.");
        }

        return Ok(details);
    }

    [HttpGet("queue-status")]
    public async Task<IActionResult> GetQueueStatus()
    {
        var queued = _queue.GetQueuedCount();
        var sessionsCount = await _db.Sessions.CountAsync().ConfigureAwait(false);
        var messagesCount = await _db.Messages.CountAsync().ConfigureAwait(false);
        var partsCount = await _db.MessageParts.CountAsync().ConfigureAwait(false);
        var recentErrors = _queue.GetRecentErrors();

        return Ok(new
        {
            queued,
            sessions = sessionsCount,
            messages = messagesCount,
            messageParts = partsCount,
            recentErrors
        });
    }

    [HttpPost("clear-errors")]
    public IActionResult ClearRecentErrors()
    {
        _queue.ClearRecentErrors();
        return NoContent();
    }

    [HttpPost("trigger-weave")]
    public async Task<IActionResult> TriggerWeave([FromBody] List<ServerMessage>? messages,
        [FromQuery] string? conversationId = null)
    {
        if (messages == null || messages.Count == 0)
            return BadRequest("Provide one or more ServerMessage in the request body.");

        if (_librarianClient == null)
            return StatusCode(503, "ILibrarianClient not available.");

        var volume = new ArchiveVolumeDto
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId ?? string.Empty,
            CreatedUtc = DateTime.UtcNow,
            Lines = messages.Select((msg, idx) => new ArchiveLineDto
            {
                Id = Guid.NewGuid(),
                VolumeId = Guid.Empty,
                Sequence = idx + 1,
                JsonLine = System.Text.Json.JsonSerializer.Serialize(new
                {
                    SemanticRole = msg.SemanticRole,
                    CreatedUtc = msg.CreatedUtc,
                    Contents = msg.Contents?.Select(c => new { c.Text, c.MediaType, c.AttachmentId })
                }),
                CreatedUtc = DateTime.UtcNow
            }).ToList()
        };

        var resp = await _librarianClient.IntakeArchiveVolumeAsync(volume, HttpContext.RequestAborted);
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("IntakeArchiveVolumeAsync returned {Status} for volume {VolumeId}", resp.StatusCode, volume.Id);
            return StatusCode((int)resp.StatusCode, new { error = "Failed to store archive volume" });
        }

        _logger.LogInformation("Archived {Count} messages for conversation {ConversationId} (volume {VolumeId}).", messages.Count, conversationId, volume.Id);
        return Ok(new { Message = "Archive volume accepted", VolumeId = volume.Id, MessageCount = messages.Count, ConversationId = conversationId });
    }

    [HttpGet("trigger-weave/demo")]
    public async Task<IActionResult> TriggerWeaveDemo([FromQuery] string? conversationId = null)
    {
        if (_librarianClient == null)
            return StatusCode(503, "ILibrarianClient not available.");

        var demo = new List<ServerMessage>
        {
            new()
            {
                SemanticRole = "system",
                Contents = new List<ServerMessageContentPart> { new("System: Begin Demo Session") }
            },
            new()
            {
                SemanticRole = "user",
                Contents = new List<ServerMessageContentPart>
                    { new("User: This is a short test of the context weaver archive pipeline.") }
            },
            new()
            {
                SemanticRole = "assistant",
                Contents = new List<ServerMessageContentPart>
                    { new("Assistant: Acknowledged. Creating an archival summary for testing purposes.") }
            }
        };

        var volume = new ArchiveVolumeDto
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId ?? string.Empty,
            CreatedUtc = DateTime.UtcNow,
            Lines = demo.Select((msg, idx) => new ArchiveLineDto
            {
                Id = Guid.NewGuid(),
                VolumeId = Guid.Empty,
                Sequence = idx + 1,
                JsonLine = System.Text.Json.JsonSerializer.Serialize(new
                {
                    SemanticRole = msg.SemanticRole,
                    CreatedUtc = msg.CreatedUtc,
                    Contents = msg.Contents?.Select(c => new { c.Text, c.MediaType, c.AttachmentId })
                }),
                CreatedUtc = DateTime.UtcNow
            }).ToList()
        };

        var resp = await _librarianClient.IntakeArchiveVolumeAsync(volume, HttpContext.RequestAborted);
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("IntakeArchiveVolumeAsync returned {Status} for volume {VolumeId}", resp.StatusCode, volume.Id);
            return StatusCode((int)resp.StatusCode, new { error = "Failed to store archive volume" });
        }

        _logger.LogInformation("Demo: archived {Count} messages for conversation {ConversationId} (volume {VolumeId}).", demo.Count, conversationId, volume.Id);
        return Ok(new { Message = "Demo archive accepted", VolumeId = volume.Id, ConversationId = conversationId, DemoCount = demo.Count });
    }
}
