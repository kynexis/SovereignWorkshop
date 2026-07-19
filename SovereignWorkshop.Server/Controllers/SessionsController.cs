using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Models;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Storage;
using SovereignWorkshop.Utils;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/[controller]")]
public class SessionsController : ControllerBase
{
    private readonly ISessionRepository _repo;
    private readonly ILibrarianClient? _librarianClient;
    private readonly ApplicationDbContext _db;
    private readonly ILogger<SessionsController> _logger;
    private readonly IHubContext<ChatHub> _hub;
    private readonly string _workspaceRoot;
    private readonly string _promptsDirectory;

    public SessionsController(ISessionRepository repo, ApplicationDbContext db, ILogger<SessionsController> logger, IHubContext<ChatHub> hub, IConfiguration config, ILibrarianClient? librarianClient = null)
    {
        _repo = repo;
        _librarianClient = librarianClient;
        _db = db;
        _logger = logger;
        _hub = hub;
        _workspaceRoot = config["WorkspaceRoot"] ?? Environment.CurrentDirectory;
        _promptsDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Prompts");
    }

    // endpoint for creating a session
    [HttpPost]
    public async Task<ActionResult<SessionResponse>> Create([FromBody] SessionRequest request) // Changed return type and request type
    {
        if (request == null) return BadRequest("Request body required.");

        var agentRole = request.CurrentGhostIdentity ?? "Assistant";
        var composedPrompt = WorkspaceContextLoader.ComposeChatSystemPrompt(
            agentRole, request.CustomInstructions, _workspaceRoot, _promptsDirectory);

        var dto = new SessionInternalDto // Use SessionInternalDto for internal operations
        {
            Id = Guid.NewGuid(),
            Name = request.Name ?? $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
            Messages = new List<ServerMessage>(), // New sessions start with no messages
            Attachments = new List<AttachmentMetadata>(), // New sessions start with no attachments
            CurrentGhostIdentity = agentRole,
            CustomInstructions = request.CustomInstructions,
            SystemInstructions = composedPrompt,
        };

        var created = await _repo.CreateAsync(dto);

        // Auto-link the implicit short-term memory collection (session_{id}) to this session.
        try
        {
            var implicitLink = new Data.Entities.SessionCollectionLink
            {
                SessionId = created.Id,
                CollectionId = created.Id,
                CollectionName = $"session_{created.Id}",
                IsWarm = true
            };
            _db.SessionCollectionLinks.Add(implicitLink);
            await _db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to create implicit session collection link for session {SessionId}.", created.Id);
        }

        return CreatedAtAction(nameof(Get), new { id = created.Id }, SessionResponse.FromSessionEntityDto(created));
    }
    
    // endpoint for updating session metadata
    [HttpPut("{id:guid}")] 
    public async Task<IActionResult> Update(Guid id, [FromBody] SessionRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Name)) return BadRequest("Name required.");

        var updated = await _repo.UpdateAsync(id, request.Name, request.CurrentGhostIdentity);
        if (!updated) return NotFound($"Session with ID {id} not found for update.");
        return NoContent(); // 204 No Content for successful update
    }

    // Patch session-level system instructions (single-source-of-truth for system prompts).
    // Request body: { "systemInstructions": "..." }
    [HttpPatch("{id:guid}/system-instructions")]
    public async Task<IActionResult> UpdateSystemInstructions(Guid id, [FromBody] JsonElement body)
    {
        if (!body.TryGetProperty("systemInstructions", out var prop))
            return BadRequest("systemInstructions required in body.");
        var newSystem = prop.ValueKind == JsonValueKind.Null ? null : prop.GetString()?.Trim();

        var ok = await _repo.UpdateSystemInstructionsAsync(id, newSystem);
        if (!ok) return NotFound($"Session with ID {id} not found for update.");
        return NoContent();
    }

    // Update agent role and compose full system prompt.
    // Request body: { "agentRole": "Observer", "customInstructions": "..." }
    [HttpPatch("{id:guid}/agent")]
    public async Task<IActionResult> UpdateAgent(Guid id, [FromBody] JsonElement body)
    {
        if (!body.TryGetProperty("agentRole", out var roleProp))
            return BadRequest("agentRole required in body.");
        var agentRole = roleProp.GetString();
        if (string.IsNullOrWhiteSpace(agentRole))
            return BadRequest("agentRole must not be empty.");

        string? customInstructions = null;
        if (body.TryGetProperty("customInstructions", out var customProp) && customProp.ValueKind != JsonValueKind.Null)
        {
            customInstructions = customProp.GetString()?.Trim();
        }

        // Compose full system prompt from agent role + custom instructions + workspace context
        var composedPrompt = WorkspaceContextLoader.ComposeChatSystemPrompt(
            agentRole, customInstructions, _workspaceRoot, _promptsDirectory);

        var ok = await _repo.UpdateAgentRoleAsync(id, agentRole, customInstructions, composedPrompt);
        if (!ok) return NotFound($"Session with ID {id} not found for update.");

        return Ok(new { agentRole, customInstructions, systemInstructions = composedPrompt });
    }

    // Update custom instructions and recompose the full system prompt with current agent role.
    // Request body: { "customInstructions": "..." }
    [HttpPatch("{id:guid}/custom-instructions")]
    public async Task<IActionResult> UpdateCustomInstructions(Guid id, [FromBody] JsonElement body)
    {
        if (!body.TryGetProperty("customInstructions", out var customProp))
            return BadRequest("customInstructions required in body.");

        string? customInstructions = null;
        if (customProp.ValueKind != JsonValueKind.Null)
        {
            customInstructions = customProp.GetString()?.Trim();
        }

        // Get current agent role from session
        var session = await _repo.GetByIdAsync(id);
        if (session == null) return NotFound($"Session with ID {id} not found.");

        var agentRole = session.SessionData.CurrentGhostIdentity ?? "Assistant";

        // Recompose full system prompt with current agent role + updated custom instructions
        var composedPrompt = WorkspaceContextLoader.ComposeChatSystemPrompt(
            agentRole, customInstructions, _workspaceRoot, _promptsDirectory);

        var ok = await _repo.UpdateCustomInstructionsAsync(id, customInstructions, composedPrompt);
        if (!ok) return NotFound($"Session with ID {id} not found for update.");

        return Ok(new { customInstructions, systemInstructions = composedPrompt });
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int skip = 0, [FromQuery] int take = 100)
    {
        var list = await _repo.ListAsync(skip, take);
        // Return a compact list
        var outList = list.Select(s => new { s.Id, s.Name, s.CreatedUtc });
        return Ok(outList);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<SessionResponse>> Get(Guid id) // Changed return type
    {
        var s = await _repo.GetByIdAsync(id);
        if (s == null) return NotFound();
        return SessionResponse.FromSessionEntityDto(s); // Return SessionResponse
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken = default)
    {
        var session = await _db.Sessions.Include(s => s.CollectionLinks).FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (session == null) return NotFound();

        // Attempt ChromaDB deletion for session_* collections only.
        // Manually-linked collections (e.g. Genesis-Memory-Core) are never deleted from ChromaDB.
        // Track links whose ChromaDB deletion failed so they can be re-inserted as orphans after cascade.
        var orphanLinks = new List<Data.Entities.SessionCollectionLink>();

        if (_librarianClient != null)
        {
            foreach (var link in session.CollectionLinks)
            {
                if (string.IsNullOrWhiteSpace(link.CollectionName)) continue;

                if (!link.CollectionName.StartsWith("session_", StringComparison.OrdinalIgnoreCase))
                {
                    // Manually-linked collection — never delete from ChromaDB.
                    continue;
                }

                try
                {
                    await _librarianClient.DeleteSessionCollectionAsync(link.CollectionName, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete ChromaDB collection {CollectionName} for session {SessionId}. Orphan link will be re-inserted for cleanup worker.", link.CollectionName, id);
                    orphanLinks.Add(link);
                }
            }
        }

        // Delete the session — cascade removes all SessionCollectionLink rows.
        var ok = await _repo.DeleteAsync(id);
        if (!ok) return NotFound();

        // Re-insert orphan link rows for collections whose ChromaDB deletion failed.
        // These rows reference a now-deleted session, making them discoverable by OrphanCollectionCleanupWorker.
        if (orphanLinks.Count > 0)
        {
            foreach (var link in orphanLinks)
            {
                _db.SessionCollectionLinks.Add(new Data.Entities.SessionCollectionLink
                {
                    SessionId = link.SessionId,
                    CollectionId = link.CollectionId,
                    CollectionName = link.CollectionName,
                    IsWarm = link.IsWarm
                });
            }

            await _db.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Re-inserted {Count} orphaned collection link(s) for session {SessionId} — cleanup worker will retry on next startup.", orphanLinks.Count, id);
        }

        return NoContent();
    }

    [HttpPost("{id:guid}/messages")]
    public async Task<IActionResult> AppendMessages(Guid id, [FromBody] List<ServerMessage> messages)
    {
        if (messages == null || !messages.Any()) return BadRequest("Messages required.");

        foreach (var message in messages)
        {
            var ok = await _repo.AppendMessageAsync(id, message);
            if (!ok) return StatusCode(500, $"Failed to append message {message.Id} to session {id}.");
        }

        return NoContent();
    }

    [HttpDelete("{id:guid}/messages/{messageId:guid}")]
    public async Task<IActionResult> DeleteMessage(Guid id, Guid messageId)
    {
        var rows = await _db.Messages
            .Where(m => m.Id == messageId && m.SessionId == id)
            .ExecuteDeleteAsync();

        if (rows == 0) return NotFound();

        await _hub.Clients.All.SendAsync("MessageDeleted", messageId);
        return NoContent();
    }

    [HttpPatch("{id:guid}/messages/{messageId:guid}")]
    public async Task<IActionResult> UpdateMessage(Guid id, Guid messageId, [FromBody] JsonElement body)
    {
        if (!body.TryGetProperty("text", out var textProp))
            return BadRequest("text required in body.");
        var newText = textProp.GetString();
        if (string.IsNullOrWhiteSpace(newText))
            return BadRequest("text must not be empty.");

        var ok = await _repo.UpdateMessageTextAsync(id, messageId, newText);
        if (!ok) return NotFound($"Message with ID {messageId} not found in session {id}.");

        // Load the updated message and broadcast via SignalR
        var session = await _repo.GetByIdAsync(id);
        var updatedMsg = session?.SessionData.Messages.FirstOrDefault(m => m.Id == messageId);
        if (updatedMsg != null)
        {
            await _hub.Clients.All.SendAsync("MessageUpdated", updatedMsg, id.ToString());
        }

        return NoContent();
    }
}
