using Microsoft.AspNetCore.Mvc;
using MEA = Microsoft.Extensions.AI;
using SovereignWorkshopServer.Models;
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
    private readonly IMessageRepository _messageRepo; // Renamed to avoid conflict
    private readonly ISessionRepository _sessionRepo; // New: Inject ISessionRepository
    private readonly IHubContext<ChatHub> _hub;
    private readonly IAttachmentStore _attachmentStore;
    private readonly AttachmentsOptions _attachOpts;

    public ChatController(MEA.IChatClient chatClient, ILogger<ChatController> logger,
        IMessageRepository messageRepo, ISessionRepository sessionRepo, IHubContext<ChatHub> hub, // Updated constructor
        IAttachmentStore attachmentStore, AttachmentsOptions attachOpts)
    {
        _chatClient = chatClient;
        _logger = logger;
        _messageRepo = messageRepo; // Assign to new name
        _sessionRepo = sessionRepo; // Assign new repo
        _hub = hub;
        _attachmentStore = attachmentStore;
        _attachOpts = attachOpts;
    }

    /// <summary>
    /// Simple chat endpoint for sending a single user message (text-only) and receiving the assistant reply.
    /// Persists both user and assistant messages and broadcasts the assistant message via SignalR.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Post([FromBody] CreateMessageRequest req, [FromQuery] Guid? sessionId = null, CancellationToken ct = default) // Added sessionId
    {
        if (req == null) return BadRequest("Request body required.");

        // Collect all textual parts into a single user text payload (preserve order).
        var textParts = req.Contents?.Where(c => !string.IsNullOrWhiteSpace(c?.Text))
            .Select(c => c.Text)
            .ToList() ?? new List<string>();

        var userText = string.Join("\n", textParts).Trim();
        if (string.IsNullOrWhiteSpace(userText))
            return BadRequest("Message must include at least one non-empty text content part.");

        // Retrieve or create session
        SessionEntityDto? sessionEntity;
        SessionDataDto sessionDataDto;

        if (sessionId.HasValue)
        {
            sessionEntity = await _sessionRepo.GetByIdAsync(sessionId.Value);
            if (sessionEntity == null)
            {
                // If session not found, create a new one
                sessionDataDto = new SessionDataDto
                {
                    Id = sessionId.Value,
                    Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
                    CreatedUtc = DateTime.UtcNow,
                    Messages = new List<GhostChatMessageDto>() // Direct assignment
                };
                sessionEntity = await _sessionRepo.CreateAsync(sessionDataDto);
            }
            else
            {
                sessionDataDto = sessionEntity.SessionData;
            }
        }
        else
        {
            // Create a new session if no sessionId is provided
            sessionDataDto = new SessionDataDto
            {
                Id = Guid.NewGuid(),
                Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
                CreatedUtc = DateTime.UtcNow,
                Messages = new List<GhostChatMessageDto>() // Direct assignment
            };
            sessionEntity = await _sessionRepo.CreateAsync(sessionDataDto);
        }

        // Build the incoming user message DTO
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

        // Add user message to session
        sessionDataDto.Messages.Add(userDto);

        try
        {
            // Persist user message within the session
            await _sessionRepo.UpdateAsync(sessionDataDto.Id, sessionDataDto); // Use UpdateAsync
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist user message within session.");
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

        // Build options using the session ID as conversation ID for persistence
        var options = new MEA.ChatOptions
        {
            ConversationId = sessionDataDto.Id.ToString()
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

        // Build assistant DTO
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

        // Add assistant message to session
        sessionDataDto.Messages.Add(assistantDto);

        try
        {
            // Persist assistant message within the session
            await _sessionRepo.UpdateAsync(sessionDataDto.Id, sessionDataDto); // Use UpdateAsync

            // Broadcast assistant message to connected clients, including the session ID
            try
            {
                await _hub.Clients.All.SendAsync("MessageAdded", assistantDto, sessionDataDto.Id, ct); // Added sessionDataDto.Id
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Broadcasting assistant message via SignalR failed.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist assistant message within session.");
        }

        // Return the assistant reply and the session ID
        return Ok(new { reply = assistantText, sessionId = sessionDataDto.Id });
    }
}
