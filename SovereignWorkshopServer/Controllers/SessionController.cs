using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Models;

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

    // Create or update session (client sends SessionDataDto and optional Name/Id)
    [HttpPost]
    public async Task<IActionResult> CreateOrUpdate([FromBody] SessionDataDto sessionDataDto, [FromQuery] string? name = null)
    {
        if (sessionDataDto == null) return BadRequest("SessionDataDto required.");

        // If a name is provided, use it, otherwise generate one.
        // If an ID is provided, use it, otherwise generate one.
        var dto = new SessionDataDto
        {
            Id = sessionDataDto.Id != Guid.Empty ? sessionDataDto.Id : Guid.NewGuid(),
            Name = name ?? sessionDataDto.Name ?? $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
            CreatedUtc = sessionDataDto.CreatedUtc == default ? DateTime.UtcNow : sessionDataDto.CreatedUtc,
            UpdatedUtc = DateTime.UtcNow,
            Messages = sessionDataDto.Id != Guid.Empty ? new List<GhostChatMessageDto>() : sessionDataDto.Messages,
            GenesisBlockContent = sessionDataDto.GenesisBlockContent,
            GenesisBlockFileName = sessionDataDto.GenesisBlockFileName,
            CurrentGhostIdentity = sessionDataDto.CurrentGhostIdentity,
            Temperature = sessionDataDto.Temperature,
            TopP = sessionDataDto.TopP,
            SelectedModel = sessionDataDto.SelectedModel,
        };

        if (sessionDataDto.Id != Guid.Empty)
        {
            // If an ID is provided, attempt to update the existing session.
            var updated = await _repo.UpdateAsync(dto.Id, dto);
            if (!updated) return NotFound($"Session with ID {dto.Id} not found for update.");
            return Ok(new { id = dto.Id, name = dto.Name, createdAt = dto.CreatedUtc });
        }
        else
        {
            // If no ID is provided, create a new session.
            var created = await _repo.CreateAsync(dto);
            return CreatedAtAction(nameof(Get), new { id = created.Id }, new { id = created.Id, name = created.Name, createdAt = created.CreatedUtc });
        }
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
    public async Task<IActionResult> Get(Guid id)
    {
        var s = await _repo.GetByIdAsync(id);
        if (s == null) return NotFound();
        return Ok(s); // returns SessionEntityDto with SessionData inside
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var ok = await _repo.DeleteAsync(id);
        if (!ok) return NotFound();
        return NoContent();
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
