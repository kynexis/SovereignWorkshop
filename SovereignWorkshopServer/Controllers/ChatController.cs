using Microsoft.AspNetCore.Mvc;
using MEA = Microsoft.Extensions.AI;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Hubs;
using SovereignWorkshopServer.Configuration;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;
using SovereignWorkshopServer.Storage;
using SovereignWorkshopServer.Utils;
using SovereignWorkshopServer.Utils.BackgroundQueue;


namespace SovereignWorkshopServer.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ChatController : ControllerBase
{
    private readonly MEA.IChatClient _chatClient;
    private readonly ILogger<ChatController> _logger;
    private readonly IMessageRepository _messageRepo; // Renamed to avoid conflict
    private readonly ISessionRepository _sessionRepo; // Inject ISessionRepository
    private readonly IServiceScopeFactory _scopeFactory; // Use scopes for background work
    private readonly IHubContext<ChatHub> _hub;
    private readonly IAttachmentStore _attachmentStore;
    private readonly AttachmentsOptions _attachOpts;
    private readonly IBackgroundTaskQueue _bgQueue;
    private readonly ApplicationDbContext _db;

    public ChatController(MEA.IChatClient chatClient, ILogger<ChatController> logger,
        IMessageRepository messageRepo, ISessionRepository sessionRepo, IHubContext<ChatHub> hub,
        IAttachmentStore attachmentStore, AttachmentsOptions attachOpts, IBackgroundTaskQueue bgQueue,
        IServiceScopeFactory scopeFactory, ApplicationDbContext db) // inject queue + scope factory
    {
        _chatClient = chatClient;
        _logger = logger;
        _messageRepo = messageRepo; // Assign to new name
        _sessionRepo = sessionRepo; // Assign new repo
        _hub = hub;
        _attachmentStore = attachmentStore;
        _attachOpts = attachOpts;
        _bgQueue = bgQueue ?? throw new ArgumentNullException(nameof(bgQueue));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _db = db;
    }

    /// <summary>
    /// Simple chat endpoint for sending a single user message (text-only) and receiving the assistant reply.
    /// Persists both user and assistant messages and broadcasts the assistant message via SignalR.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Post([FromBody] CreateMessageRequest req, CancellationToken ct = default)
    {
        if (req == null) return BadRequest("Request body required.");

        Guid? sessionId = null;
        if (!string.IsNullOrWhiteSpace(req.SessionId) && Guid.TryParse(req.SessionId, out var parsedFromBody))
        {
            sessionId = parsedFromBody;
        }

        // Capture optional client correlation id (from frontend) so we can echo it in the response and broadcast.
        var clientMessageId = string.IsNullOrWhiteSpace(req.ClientMessageId) ? null : req.ClientMessageId;


        // Collect all textual parts into a single user text payload (preserve order).
        var textParts = req.Contents?.Where(c => !string.IsNullOrWhiteSpace(c?.Text))
            .Select(c => c.Text)
            .ToList() ?? new List<string?>();

        var userText = string.Join("\n", textParts).Trim();
        // Removed the check for empty userText here, as messages can now be purely attachments.

        // Retrieve or create session FIRST, before processing attachments
        SessionInternalDto sessionDataDto;
        if (sessionId.HasValue)
        {
            var sessionEntity = await _sessionRepo.GetByIdAsync(sessionId.Value);
            if (sessionEntity == null)
            {
                // If session not found, create a new one with the provided sessionId
                var newSessionDto = new SessionInternalDto
                {
                    Id = sessionId.Value,
                    Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
                    CreatedUtc = DateTime.UtcNow,
                    Messages = new List<GhostChatMessageDto>()
                };
                await _sessionRepo.CreateAsync(newSessionDto);
                sessionDataDto = newSessionDto;
            }
            else
            {
                sessionDataDto = sessionEntity.SessionData;
            }
        }
        else
        {
            // Create a new session if no sessionId is provided
            var newSessionDto = new SessionInternalDto
            {
                Id = Guid.NewGuid(),
                Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
                CreatedUtc = DateTime.UtcNow,
                Messages = new List<GhostChatMessageDto>()
            };
            await _sessionRepo.CreateAsync(newSessionDto);
            sessionDataDto = newSessionDto;
            sessionId = newSessionDto.Id; // Update the sessionId to the new Guid
        }

        // Process attachments: save physical files and update DataUri to reference them
        var processedContents = new List<ChatMessageContentPartDto>();
        foreach (var contentPart in req.Contents ?? new List<ChatMessageContentPartDto>())
        {
            try // Add try-catch here
            {
                if (!string.IsNullOrWhiteSpace(contentPart.DataUri) && contentPart.DataUri.StartsWith("data:"))
                {
                    _logger.LogDebug("Attempting to save attachment for SessionId: {SessionId}", sessionDataDto.Id); // Add this log
                    // This is a base64 encoded attachment from the frontend
                    // We need to save the physical file and create an AttachmentEntity
                    var fileName = contentPart.Text ?? Guid.NewGuid().ToString(); // Use text as filename hint, or generate
                    var attachmentMetadata = await _attachmentStore.SaveAttachmentAsync(
                        contentPart.DataUri,
                        fileName,
                        contentPart.MediaType ?? "application/octet-stream",
                        sessionDataDto.Id
                    );

                    // Check if the attachment is already tracked
                    var existingAttachment = _db.Attachments.Local.FirstOrDefault(a => a.Id == attachmentMetadata.Id);
                    if (existingAttachment == null)
                    {
                        // Add the attachment to the database context to be saved
                        _db.Attachments.Add(new AttachmentEntity
                        {
                            Id = attachmentMetadata.Id,
                            FileName = attachmentMetadata.FileName,
                            ContentType = attachmentMetadata.ContentType,
                            RelativePath = attachmentMetadata.RelativePath,
                            Size = attachmentMetadata.Size,
                            UploadedUtc = DateTime.UtcNow,
                            SessionId = sessionDataDto.Id
                        });
                        await _db.SaveChangesAsync(ct); // Save the attachment entity
                    }

                    // Update the content part to reference the saved attachment, but pass the original to the builder
                    processedContents.Add(new ChatMessageContentPartDto
                    {
                        AttachmentId = attachmentMetadata.Id,
                        MediaType = contentPart.MediaType,
                        Text = contentPart.Text, // Keep text if it was a filename hint
                        DataUri = null // Do not store DataUri in DB
                    });
                }
                else
                {
                    // Regular text part or already-processed attachment reference
                    processedContents.Add(contentPart);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing attachment content part in ChatController.Post. ContentPart: {ContentPart}", contentPart);
                return StatusCode(500, new { error = "Error processing attachment content part", details = ex.Message });
            }
        }

        // Build the incoming user message DTO
        var userDto = new GhostChatMessageDto
        {
            Id = Guid.NewGuid(),
            SessionId = sessionDataDto.Id,
            SemanticRole = string.IsNullOrWhiteSpace(req.SemanticRole) ? "User" : req.SemanticRole,
            Contents = processedContents, // Use processed contents
            GhostIdentity = req.GhostIdentity,
            IsTransient = req.IsTransient,
            DoNotSummarize = false,
            IsForModel = req.IsForModel,
            AttachmentBookmarks = req.AttachmentBookmarks != null ? new List<string>(req.AttachmentBookmarks) : null,
            CreatedUtc = req.CreatedUtc ?? DateTime.UtcNow,
            ClientMessageId = clientMessageId // Ensure ClientMessageId is passed
        };

        // Add user message to session
        sessionDataDto.Messages.Add(userDto);

        // Broadcast the user message to all clients, including the sender
        try
        {
            await _hub.Clients.All.SendAsync("MessageAdded", userDto, sessionDataDto.Id.ToString(), userDto.ClientMessageId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Broadcasting user message via SignalR failed.");
        }

        // Persist user message within the session asynchronously using append-only API.
        try
        {
            // Enqueue and do not await the result of the work itself (worker executes it).
            // We await the EnqueueAsync call only to ensure the work item was accepted by the queue.
            await _bgQueue.EnqueueAsync(async ct =>
            {
                try
                {
                    // Resolve a scoped repository inside the background worker to avoid using a disposed scoped instance.
                    using var scope = _scopeFactory.CreateScope();
                    var repo = scope.ServiceProvider.GetRequiredService<ISessionRepository>();
                    await repo.AppendMessageAsync(sessionDataDto.Id, userDto).ConfigureAwait(false);
                }
                catch (Exception bgEx)
                {
                    _logger.LogError(bgEx, "Background append of user message failed.");
                }
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to enqueue background persistence for user message.");
        }


        // --- Build AI content parts including text AND attachments ---
        // Use the server-side builder to construct MEA.AIContent from the persisted user DTO.
        // Note: ServerContentPartsBuilder expects the DTO shape (GhostChatMessageDto).
        var parts = await ServerContentPartsBuilder.BuildContentPartsForMessageAsync(
            userDto, // message DTO (contains Contents + AttachmentBookmarks)
            _attachmentStore, // metadata store (may be in-memory or DB-backed)
            _attachOpts?.BasePath, // base path where attachments are physically stored
            _logger); // optional logger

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
            SessionId = sessionDataDto.Id,
            SemanticRole = "Assistant",
            Contents = new List<ChatMessageContentPartDto> { new ChatMessageContentPartDto(assistantText) },
            GhostIdentity = null,
            IsTransient = false,
            DoNotSummarize = false,
            IsForModel = true,
            AttachmentBookmarks = null,
            CreatedUtc = DateTime.UtcNow,
            ClientMessageId = null
        };

        // Add assistant message to session
        sessionDataDto.Messages.Add(assistantDto);

        try
        {
            await _bgQueue.EnqueueAsync(async ct =>
            {
                try
                {
                    // Resolve scoped repo inside worker.
                    using var scope = _scopeFactory.CreateScope();
                    var repo = scope.ServiceProvider.GetRequiredService<ISessionRepository>();
                    await repo.AppendMessageAsync(sessionDataDto.Id, assistantDto).ConfigureAwait(false);
                }
                catch (Exception bgEx)
                {
                    _logger.LogError(bgEx, "Background append of assistant message failed.");
                }
            }).ConfigureAwait(false);


            // Broadcast assistant message to connected clients, including the session ID
            try
            {
                await _hub.Clients.All.SendAsync("MessageAdded", assistantDto, sessionDataDto.Id.ToString(),
                    ct); // Added sessionDataDto.Id
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Broadcasting assistant message via SignalR failed.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to enqueue background persistence for assistant message.");
        }

        // Return the assistant reply and the session ID
        return Ok(new
        {
            reply = assistantText,
            sessionId = sessionDataDto.Id, // Ensure client knows the session ID
            sessionName = sessionDataDto.Name, // Ensure client knows the session name
            clientMessageId // echo correlation ID
        });
    }
}