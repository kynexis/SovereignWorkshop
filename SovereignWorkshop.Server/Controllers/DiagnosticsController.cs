using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.SemanticKernel.Memory;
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

# pragma warning disable SKEXP0001

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/[controller]")]
public class DiagnosticsController : ControllerBase
{
    private readonly IDiagnosticsService _diagnosticsService;
    private readonly IBackgroundTaskQueue _queue;
    private readonly ApplicationDbContext _db;
    private readonly IHostEnvironment _env;
    private readonly IMemoryStore? _memoryStore;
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
        // Resolve IMemoryStore optionally so controller can work when WorkshopMemory is not registered.
        _memoryStore = serviceProvider.GetService(typeof(IMemoryStore)) as IMemoryStore;
        _librarianClient = serviceProvider.GetService(typeof(ILibrarianClient)) as ILibrarianClient;
        _logger = logger;
        _llmSettings = llmSettings;
        _cfg = cfg ?? throw new ArgumentNullException(nameof(cfg));
    }


    [HttpGet("llm-settings")]
    public IActionResult GetLlmSettings()
    {
        // Resolve LlamaServer config values to determine active model name.
        string? activeModelName = null;
        if (_llmSettings.UseLocalLlm)
        {
            // Prefer LlamaServer:Local:ChatModel
            activeModelName = _cfg.GetValue<string?>("LlamaServer:Local:ChatModel")
                              ?? _cfg.GetValue<string?>("LlamaServer:Local:Model")
                              ?? "Unknown";
        }
        else
        {
            // If not using local LLM, prefer Gemini configured model name, but fall back to Archivist librarian model from LlamaServer
            activeModelName = _llmSettings.GeminiModelName
                              ?? _cfg.GetValue<string?>("LlamaServer:Archivist:LibrarianModel")
                              ?? "Unknown";
        }

        return Ok(new LlmSettingsRequest
        {
            UseLocalLlm = _llmSettings.UseLocalLlm,
            UseGemini = _llmSettings.UseGemini,
            UseVertexAi = _llmSettings.UseVertexAi,
            GeminiModelName = _llmSettings.GeminiModelName,
            ActiveModelName = activeModelName ?? "Unknown"
        });
    }

    [HttpGet("llm-diagnostics")]
    public IActionResult GetLlmDiagnostics()
    {
        // Resolve the active ILLMClient implementation (if any) from the request scope
        var client = HttpContext.RequestServices.GetService(typeof(ILLMClient)) as ILLMClient;
        var adapterType = client?.GetType().Name ?? "None";

        // Read a few helpful config values (do not return secrets)
        var cfg = HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        var geminiApiKeyConfigured = !string.IsNullOrWhiteSpace(cfg["GeminiChat:ApiKey"]);
        var projectId = cfg["GeminiChat:GcpProjectId"] ?? cfg["GCP_PROJECT_ID"];
        var region = cfg["GeminiChat:GcpRegion"] ?? cfg["GCP_REGION"];
        var model = cfg["GeminiChat:Model"] ?? string.Empty;

        return Ok(new
        {
            AdapterType = adapterType,
            UseVertexAI = _llmSettings.UseVertexAi,
            UseGemini = _llmSettings.UseGemini,
            GeminiApiKeyConfigured = geminiApiKeyConfigured,
            ProjectId = projectId,
            Region = region,
            Model = model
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