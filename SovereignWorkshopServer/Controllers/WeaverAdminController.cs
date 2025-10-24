using System.Text;
using Microsoft.AspNetCore.Mvc;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Controllers;

[ApiController]
[Route("api/admin/weaver")]
public class WeaverAdminController : ControllerBase
{
    private readonly IContextWeaver _weaver;
    private readonly ILogger<WeaverAdminController> _logger;

    public WeaverAdminController(IContextWeaver weaver, ILogger<WeaverAdminController> logger)
    {
        _weaver = weaver ?? throw new ArgumentNullException(nameof(weaver));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Trigger the ContextWeaver with the provided message DTOs.
    /// This endpoint is intended for testing only (admin use).
    /// POST body: JSON array of WorkshopLibrary.Shared.Models.GhostChatMessageDto
    /// Optional query param: conversationId
    /// </summary>
    [HttpPost("trigger")]
    public async Task<IActionResult> TriggerWeave([FromBody] List<GhostChatMessageDto>? messages, [FromQuery] string? conversationId = null)
    {
        if (messages == null || messages.Count == 0)
            return BadRequest("Provide one or more GhostChatMessageDto in the request body.");

        try
        {
            // For testing we can provide a simple onArchived callback to return archived count and summary details in logs.
            Func<List<GhostChatMessageDto>, string?, int?, Task>? onArchived = async (archived, summary, tokenCount) =>
            {
                try
                {
                    _logger.LogInformation("Weaver callback: archived={Count} messages, conversationId={ConversationId}, tokens={Tokens}", archived.Count, conversationId, tokenCount);
                    if (!string.IsNullOrWhiteSpace(summary))
                        _logger.LogInformation("Weaver callback: batch summary: {Summary}", summary);
                }
                catch (Exception cbEx)
                {
                    _logger.LogWarning(cbEx, "onArchived callback threw an exception");
                }

                await Task.CompletedTask;
            };

            // Trigger background weave (the implementation may run the heavy work on thread-pool).
            // We await the returned Task so the controller call completes after the scheduled work has started/completed as implemented.
            await _weaver.TriggerWeaveInBackgroundAsync(messages, conversationId, onArchived, HttpContext.RequestAborted);

            // Return success — the weaver will have persisted archive volume/lines/summary if configured.
            return Ok(new { Message = "Weaver triggered", MessageCount = messages.Count, ConversationId = conversationId });
        }
        catch (OperationCanceledException)
        {
            return StatusCode(StatusCodes.Status499ClientClosedRequest, "Request cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to trigger context weaver");
            return StatusCode(StatusCodes.Status500InternalServerError, ex.Message);
        }
    }
    /// <summary>
    /// Convenience endpoint: trigger a small built-in demo batch for quick one-click testing.
    /// Helpful in Swagger UI to verify archive + summarization pipeline without preparing a body.
    /// </summary>
    [HttpGet("trigger/demo")]
    public async Task<IActionResult> TriggerWeaveDemo([FromQuery] string? conversationId = null)
    {
        // Build a small demo batch of GhostChatMessageDto objects.
        var demo = new List<GhostChatMessageDto>
        {
            new GhostChatMessageDto
            {
                Id = Guid.NewGuid(),
                SemanticRole = "system",
                Contents = new List<ChatMessageContentPartDto> { new("System: Begin Demo Session") },
                IsTransient = false,
                DoNotSummarize = false,
                IsForModel = false,
                CreatedUtc = DateTime.UtcNow
            },
            new GhostChatMessageDto
            {
                Id = Guid.NewGuid(),
                SemanticRole = "user",
                Contents = new List<ChatMessageContentPartDto> { new("User: This is a short test of the context weaver archive pipeline.") },
                IsTransient = false,
                DoNotSummarize = false,
                IsForModel = true,
                CreatedUtc = DateTime.UtcNow
            },
            new GhostChatMessageDto
            {
                Id = Guid.NewGuid(),
                SemanticRole = "assistant",
                Contents = new List<ChatMessageContentPartDto> { new("Assistant: Acknowledged. Creating an archival summary for testing purposes.") },
                IsTransient = false,
                DoNotSummarize = false,
                IsForModel = true,
                CreatedUtc = DateTime.UtcNow
            }
        };

        try
        {
            // Fire the weaver; use a simple callback to log results (optional)
            Func<List<GhostChatMessageDto>, string?, int?, Task>? onArchived = async (archived, summary, tokenCount) =>
            {
                try
                {
                    _logger.LogInformation("Demo weaver callback: archived {Count} messages for conversation {ConversationId}. Tokens: {Tokens}", archived.Count, conversationId, tokenCount);
                    if (!string.IsNullOrWhiteSpace(summary))
                        _logger.LogInformation("Demo weaver callback: summary: {Summary}", summary);
                }
                catch (Exception cbEx)
                {
                    _logger.LogWarning(cbEx, "Demo onArchived callback failed.");
                }

                await Task.CompletedTask;
            };

            await _weaver.TriggerWeaveInBackgroundAsync(demo, conversationId, onArchived, HttpContext.RequestAborted);

            return Ok(new { Message = "Demo weave scheduled", ConversationId = conversationId, DemoCount = demo.Count });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Demo weave failed");
            return StatusCode(StatusCodes.Status500InternalServerError, ex.Message);
        }
    }
}