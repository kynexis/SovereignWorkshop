using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Storage; // Add this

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

    // New endpoint for creating a session
    [HttpPost]
    public async Task<ActionResult<SessionResponseDto>> Create([FromBody] SessionRequestDto request) // Changed return type and request type
    {
        if (request == null) return BadRequest("Request body required.");

        var dto = new SessionInternalDto // Use SessionInternalDto for internal operations
        {
            Id = Guid.NewGuid(),
            Name = request.Name ?? $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
            Messages = new List<GhostChatMessageDto>(), // New sessions start with no messages
            Attachments = new List<AttachmentMetadata>() // New sessions start with no attachments
        };

        var created = await _repo.CreateAsync(dto); // Call repo method
        return CreatedAtAction(nameof(Get), new { id = created.Id }, SessionResponseDto.FromSessionEntityDto(created)); // Return SessionResponseDto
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
    public async Task<ActionResult<SessionResponseDto>> Get(Guid id) // Changed return type
    {
        var s = await _repo.GetByIdAsync(id);
        if (s == null) return NotFound();
        return SessionResponseDto.FromSessionEntityDto(s); // Return SessionResponseDto
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var ok = await _repo.DeleteAsync(id);
        if (!ok) return NotFound();
        return NoContent();
    }

    [HttpPut("{id:guid}")] // New endpoint for updating session metadata
    public async Task<IActionResult> Update(Guid id, [FromBody] SessionRequestDto request) // Changed request type
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Name)) return BadRequest("Name required.");

        var updated = await _repo.UpdateAsync(id, request.Name); // Call updated repo method
        if (!updated) return NotFound($"Session with ID {id} not found for update.");
        return NoContent(); // 204 No Content for successful update
    }

    [HttpPost("{id:guid}/messages")]
    public async Task<IActionResult> AppendMessages(Guid id, [FromBody] List<GhostChatMessageDto> messages)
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
