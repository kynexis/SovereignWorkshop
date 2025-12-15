using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using SovereignWorkshop.Adapters.Converters;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Configuration;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Repositories;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/v1/[controller]")]
public class ChatController : ControllerBase
{
    private readonly IMessageRepository _messageRepository;
    private readonly IHubContext<ChatHub> _hubContext;
    private readonly LlmSettings _llmSettings;

    public ChatController(IMessageRepository messageRepository, IHubContext<ChatHub> hubContext)
    {
        _messageRepository = messageRepository;
        _hubContext = hubContext;
        _llmSettings = new LlmSettings();
    }

    public record InjectContextRequest(string SessionId, string Content, string FileName);

    [HttpPost("inject-context")]
    public async Task<IActionResult> InjectContext([FromBody] InjectContextRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.SessionId) || string.IsNullOrWhiteSpace(request.Content))
        {
            return BadRequest("SessionId and Content are required.");
        }

        if (!Guid.TryParse(request.SessionId, out var sessionIdGuid))
        {
            return BadRequest("Invalid SessionId format.");
        }

        var message = new ServerMessage
        {
            Id = Guid.NewGuid(),
            SessionId = sessionIdGuid,
            SemanticRole = _llmSettings.UseDeveloperRole ? "Developer" : "System", 
            Contents = new List<ServerMessageContentPart>
            {
                new()
                {
                    MediaType = "text/plain",
                    // Add a header to indicate the origin of the code snippet.
                    Text = $"Code from {request.FileName}:\n```\n{request.Content}\n```"
                }
            },
            IsForModel = true,
            IsTransient = false,
            CreatedUtc = DateTime.UtcNow
        };
        
        var createdMessage = await _messageRepository.CreateAsync(message);
        
        // Broadcast the new message to all clients in the session group
        await _hubContext.Clients.Group(request.SessionId).SendAsync("MessageAdded", createdMessage, request.SessionId, createdMessage.ClientMessageId);
        
        return Ok(createdMessage);
    }
}
