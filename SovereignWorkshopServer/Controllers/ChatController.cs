using Microsoft.AspNetCore.Mvc;
using MEA = Microsoft.Extensions.AI;
using WorkshopLibrary.Shared.Models;
using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Hubs;
using SovereignWorkshopServer.Configuration;
using SovereignWorkshopServer.Storage;
using SovereignWorkshopServer.Utils;
using Microsoft.AspNetCore.SignalR;

namespace SovereignWorkshopServer.Controllers;


[ApiController]
[Route("api/[controller]")]
public class ChatController : ControllerBase
{
    private readonly MEA.IChatClient _chatClient;
    private readonly ILogger<ChatController> _logger;
    private readonly IMessageRepository _repo;
    private readonly IHubContext<ChatHub> _hub;
    private readonly IAttachmentStore _attachmentStore;
    private readonly AttachmentsOptions _attachOpts;

    // constructor: add attachmentStore and attachOpts
    public ChatController(MEA.IChatClient chatClient, ILogger<ChatController> logger,
        IMessageRepository repo, IHubContext<ChatHub> hub,
        IAttachmentStore attachmentStore, AttachmentsOptions attachOpts)
    {
        _chatClient = chatClient;
        _logger = logger;
        _repo = repo;
        _hub = hub;
        _attachmentStore = attachmentStore;
        _attachOpts = attachOpts;
    }

    /// <summary>
    /// Simple chat endpoint for sending a single user message (text-only) and receiving the assistant reply.
    /// Persists both user and assistant messages and broadcasts the assistant message via SignalR.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Post([FromBody] CreateMessageRequest req, CancellationToken ct = default)
    {
        if (req == null) return BadRequest("Request body required.");

        // Collect all textual parts into a single user text payload (preserve order).
        var textParts = req.Contents?.Where(c => !string.IsNullOrWhiteSpace(c?.Text))
            .Select(c => c.Text)
            .ToList() ?? new List<string>();

        var userText = string.Join("\n", textParts).Trim();
        if (string.IsNullOrWhiteSpace(userText))
            return BadRequest("Message must include at least one non-empty text content part.");

        // Build and persist the incoming user message DTO
        var userDto = new GhostChatMessageDto
        {
            Id = Guid.NewGuid(),
            SemanticRole = string.IsNullOrWhiteSpace(req.SemanticRole) ? "User" : req.SemanticRole,
            Contents = req.Contents?.Select(c => new ChatMessageContentPartDto(c.Text, c.DataUri, c.MediaType)).ToList() ?? new List<ChatMessageContentPartDto>(),
            GhostIdentity = req.GhostIdentity,
            IsTransient = req.IsTransient,
            IsSacred = false,
            IsForModel = req.IsForModel,
            AttachmentBookmarks = req.AttachmentBookmarks != null ? new List<string>(req.AttachmentBookmarks) : null,
            CreatedUtc = req.CreatedUtc ?? DateTime.UtcNow
        };

        try
        {
            // Persist user message (so it has stable id/timestamp)
            var persistedUser = await _repo.CreateAsync(userDto);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist user message.");
            // continue: we'll still attempt model call but warn the caller
        }

        // --- Build AI content parts including text AND attachments ---
        // Use the server-side builder to construct MEA.AIContent from the persisted user DTO.
        // Note: ServerContentPartsBuilder expects the DTO shape (GhostChatMessageDto).
        var parts = await ServerContentPartsBuilder.BuildContentPartsForMessageAsync(
            userDto,                            // message DTO (contains Contents + AttachmentBookmarks)
            _attachmentStore,                   // metadata store (may be in-memory or DB-backed)
            _attachOpts?.BasePath,              // base path where attachments are physically stored
            _logger);                           // optional logger

        if (parts.Count == 0)
        {
            // If no parts (unexpected), ensure at least the textual userText is included so model gets something.
            parts.Add(new MEA.TextContent(userText));
        }

        var chatMessage = new MEA.ChatMessage(MEA.ChatRole.User, parts);

        // Build options using an ephemeral conversation id for single-turn test
        var options = new MEA.ChatOptions
        {
            ConversationId = Guid.NewGuid().ToString()
        };

        MEA.ChatResponse? chatResponse = null;
        try
        {
            chatResponse = await _chatClient.GetResponseAsync(new[] { chatMessage }, options, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Chat client call failed.");
            return StatusCode(500, new { error = "Chat client call failed", details = ex.Message });
        }

        // Extract assistant reply text (concatenate text parts if multiple)
        var respMsg = chatResponse.Messages.FirstOrDefault();
        var textContentParts = respMsg?.Contents.OfType<MEA.TextContent>().Select(tc => tc.Text)
                                    .Where(s => !string.IsNullOrWhiteSpace(s)).ToList() ?? new List<string>();
        var assistantText = textContentParts.Any() ? string.Join("\n", textContentParts).Trim() : string.Empty;

        // Build assistant DTO and persist + broadcast
        var assistantDto = new GhostChatMessageDto
        {
            Id = Guid.NewGuid(),
            SemanticRole = "Assistant",
            Contents = new List<ChatMessageContentPartDto> { new ChatMessageContentPartDto(assistantText) },
            GhostIdentity = null,
            IsTransient = false,
            IsSacred = false,
            IsForModel = false,
            AttachmentBookmarks = null,
            CreatedUtc = DateTime.UtcNow
        };

        try
        {
            var persistedAssistant = await _repo.CreateAsync(assistantDto);

            // Broadcast assistant message to connected clients
            try
            {
                await _hub.Clients.All.SendAsync("MessageAdded", persistedAssistant, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Broadcasting assistant message via SignalR failed.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist assistant message.");
        }

        // Return the assistant reply
        return Ok(new { reply = assistantText });
    }
}