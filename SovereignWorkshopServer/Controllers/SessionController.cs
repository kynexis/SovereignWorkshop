using System.Text.Json;
using SovereignWorkshop.Chat.Storage;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Models.Internal;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Models.Responses;
using SovereignWorkshopServer.Storage;

namespace SovereignWorkshopServer.Controllers;

[ApiController]
[Route("api/[controller]")]
public class SessionsController : ControllerBase
{
    private readonly ISessionRepository _repo;

    public SessionsController(ISessionRepository repo)
    {
        _repo = repo;
    }

    // endpoint for creating a session
    [HttpPost]
    public async Task<ActionResult<SessionResponse>> Create([FromBody] SessionRequest request) // Changed return type and request type
    {
        if (request == null) return BadRequest("Request body required.");

        var dto = new SessionInternalDto // Use SessionInternalDto for internal operations
        {
            Id = Guid.NewGuid(),
            Name = request.Name ?? $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
            Messages = new List<ServerMessage>(), // New sessions start with no messages
            Attachments = new List<AttachmentMetadata>(), // New sessions start with no attachments
            CurrentGhostIdentity = request.CurrentGhostIdentity, // Map CurrentGhostIdentity
        };

        var created = await _repo.CreateAsync(dto);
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
    public async Task<IActionResult> Delete(Guid id)
    {
        var ok = await _repo.DeleteAsync(id);
        if (!ok) return NotFound();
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
}
