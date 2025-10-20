using Microsoft.AspNetCore.Mvc;
using SovereignWorkshopServer.Repositories;
using WorkshopLibrary.Shared.Models;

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

    // Create or update session (client sends SessionData and optional Name/Id)
    [HttpPost]
    public async Task<IActionResult> CreateOrUpdate([FromBody] SessionData sessionData, [FromQuery] string? name = null)
    {
        if (sessionData == null) return BadRequest("SessionData required.");
        var dto = new SessionDataDto
        {
            Id = sessionData.SessionId != Guid.Empty ? sessionData.SessionId : Guid.NewGuid(),
            Name = name ?? $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
            CreatedUtc = DateTime.UtcNow,
            SessionData = new SessionData
            {
                Messages = sessionData.Messages,
                GenesisBlockContent = sessionData.GenesisBlockContent,
                GenesisBlockFileName = sessionData.GenesisBlockFileName,
                CurrentGhostIdentity = sessionData.CurrentGhostIdentity,
                Temperature = sessionData.Temperature,
                TopP = sessionData.TopP,
                SelectedModel = sessionData.SelectedModel,
            }
        };

        var created = await _repo.CreateAsync(dto);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, new { id = created.Id, name = created.Name, createdAt = created.CreatedUtc });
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
}