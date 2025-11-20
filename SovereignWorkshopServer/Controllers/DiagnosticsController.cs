using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.SemanticKernel.Memory;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Weaver;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Utils.BackgroundQueue;
using SovereignWorkshopServer.Configuration;
using SovereignWorkshopServer.Models.DTOs;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Services.Chroma_Obsolete;

# pragma warning disable SKEXP0001

namespace SovereignWorkshopServer.Controllers;

[ApiController]
[Route("api/[controller]")]
public class DiagnosticsController : ControllerBase
{
    private readonly IDiagnosticsService _diagnosticsService;
    private readonly IBackgroundTaskQueue _queue;
    private readonly ApplicationDbContext _db;
    private readonly IHostEnvironment _env;
    private readonly IMemoryStore? _memoryStore;
    private readonly IContextWeaver _weaver;
    private readonly ILogger<DiagnosticsController> _logger;
    private readonly LlmSettings _llmSettings;
    private readonly OllamaOptions _ollamaOptions;


    public DiagnosticsController(IDiagnosticsService diagnosticsService, IBackgroundTaskQueue queue,
        ApplicationDbContext db, IHostEnvironment env, IServiceProvider serviceProvider, IContextWeaver weaver,
        ILogger<DiagnosticsController> logger, LlmSettings llmSettings, OllamaOptions ollamaOptions)
    {
        _diagnosticsService = diagnosticsService;
        _queue = queue;
        _db = db;
        _env = env;
        // Resolve IMemoryStore optionally so controller can work when WorkshopMemory is not registered.
        _memoryStore = serviceProvider.GetService(typeof(IMemoryStore)) as IMemoryStore;
        _weaver = weaver;
        _logger = logger;
        _llmSettings = llmSettings;
        _ollamaOptions = ollamaOptions;
    }


    [HttpGet("llm-settings")]
    public IActionResult GetLlmSettings()
    {
        var activeModelName = _llmSettings.UseLocalLlm ? _ollamaOptions.ChatModel : _llmSettings.GeminiModelName;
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

    [HttpGet("chroma-collections")]
    public async Task<IActionResult> GetChromaCollections([FromQuery] bool refreshFromChroma = false,
        CancellationToken ct = default)
    {
        if (!_env.IsDevelopment())
        {
            return Forbid();
        }

        object? cached = null;
        object? live = null;

        if (_memoryStore is CustomChromaMemoryStore chromaStore)
        {
            cached = chromaStore.GetCachedCollectionsForDebug();
            if (refreshFromChroma)
            {
                live = await chromaStore.GetLiveCollectionsForDebugAsync(ct);
            }
        }
        else if (_memoryStore == null)
        {
            cached = "Memory store is not registered (workshop memory disabled).";
        }
        else
        {
            cached = "Memory store is not CustomChromaMemoryStore";
        }

        return Ok(new { Cached = cached, Live = live });
    }

    [HttpPost("trigger-weave")]
    public async Task<IActionResult> TriggerWeave([FromBody] List<ServerMessage>? messages,
        [FromQuery] string? conversationId = null)
    {
        if (messages == null || messages.Count == 0)
            return BadRequest("Provide one or more ServerMessage in the request body.");

        Func<List<ServerMessage>, string?, int?, Task> onArchived = (archived, summary, tokenCount) =>
        {
            _logger.LogInformation(
                "Weaver callback: archived={Count} messages, conversationId={ConversationId}, tokens={Tokens}",
                archived.Count, conversationId, tokenCount);
            if (!string.IsNullOrWhiteSpace(summary))
                _logger.LogInformation("Weaver callback: batch summary: {Summary}", summary);
            return Task.CompletedTask;
        };

        await _weaver.TriggerWeaveInBackgroundAsync(messages, conversationId, onArchived, HttpContext.RequestAborted);

        return Ok(new { Message = "Weaver triggered", MessageCount = messages.Count, ConversationId = conversationId });
    }

    [HttpGet("trigger-weave/demo")]
    public async Task<IActionResult> TriggerWeaveDemo([FromQuery] string? conversationId = null)
    {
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

        Func<List<ServerMessage>, string?, int?, Task> onArchived = (archived, summary, tokenCount) =>
        {
            _logger.LogInformation(
                "Demo weaver callback: archived {Count} messages for conversation {ConversationId}. Tokens: {Tokens}",
                archived.Count, conversationId, tokenCount);
            if (!string.IsNullOrWhiteSpace(summary))
                _logger.LogInformation("Demo weaver callback: summary: {Summary}", summary);
            return Task.CompletedTask;
        };

        await _weaver.TriggerWeaveInBackgroundAsync(demo, conversationId, onArchived, HttpContext.RequestAborted);

        return Ok(new { Message = "Demo weave scheduled", ConversationId = conversationId, DemoCount = demo.Count });
    }

    [HttpGet("codex-collections")]
    public async Task<IActionResult> GetCodexCollections(CancellationToken ct = default)
    {
        if (!_env.IsDevelopment())
        {
            return Forbid();
        }

        if (_memoryStore is not CustomChromaMemoryStore chromaStore)
        {
            return BadRequest("Memory store is not CustomChromaMemoryStore.");
        }

        var collections = new List<string>();
        await foreach (var collection in chromaStore.GetCollectionsAsync(ct))
        {
            collections.Add(collection);
        }

        return Ok(collections);
    }

    [HttpPut("sessions/{sessionId:guid}/collection")]
    public async Task<IActionResult> LinkSessionToCollection([FromRoute] Guid sessionId,
        [FromBody] LinkCollectionDto dto, CancellationToken ct = default)
    {
        if (!_env.IsDevelopment())
        {
            return Forbid();
        }

        var session = await _db.Sessions.FindAsync(new object[] { sessionId }, ct);
        if (session == null)
        {
            return NotFound($"Session with ID {sessionId} not found.");
        }

        session.CodexCollectionName = dto.CollectionName;
        _db.Sessions.Update(session);
        await _db.SaveChangesAsync(ct);

        return Ok(new { Message = $"Session {sessionId} linked to collection {dto.CollectionName}" });
    }
}