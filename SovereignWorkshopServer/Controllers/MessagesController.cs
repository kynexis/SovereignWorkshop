using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using SovereignWorkshopServer.Hubs;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Repositories;

namespace SovereignWorkshopServer.Controllers;

[ApiController]
[Route("api/[controller]")]
public class MessagesController : ControllerBase
{
    private readonly IMessageRepository _repo;
    private readonly IHubContext<ChatHub> _hub;

    public MessagesController(IMessageRepository repo, IHubContext<ChatHub> hub)
    {
        _repo = repo;
        _hub = hub;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int skip = 0, [FromQuery] int take = 100)
    {
        var list = await _repo.ListAsync(skip, take);
        return Ok(list);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id)
    {
        var msg = await _repo.GetByIdAsync(id);
        if (msg == null) return NotFound();
        return Ok(msg);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateMessageRequest req)
    {
        if (req == null) return BadRequest();
        var dto = new ServerMessage
        {
            Id = Guid.NewGuid(),
            SessionId = Guid.TryParse(req.SessionId, out var sessionIdGuid) ? sessionIdGuid : Guid.Empty,
            SemanticRole = string.IsNullOrWhiteSpace(req.SemanticRole) ? "User" : req.SemanticRole,
            Contents = req.Contents ?? new List<ServerMessageContentPart>(),
            GhostIdentity = req.GhostIdentity,
            IsTransient = req.IsTransient,
            DoNotSummarize = false,
            IsForModel = req.IsForModel,
            AttachmentBookmarks = req.AttachmentBookmarks != null ? new List<string>(req.AttachmentBookmarks) : null,
            CreatedUtc = req.CreatedUtc ?? DateTime.UtcNow
        };

        var created = await _repo.CreateAsync(dto);

        // Broadcast to connected clients that a message was added
        try
        {
            await _hub.Clients.All.SendAsync("MessageAdded", created);
        }
        catch
        {
            // do not fail the request if broadcasting fails; log as needed
        }

        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] ServerMessage update)
    {
        if (update == null || id != update.Id) return BadRequest();
        var exists = await _repo.GetByIdAsync(id);
        if (exists == null) return NotFound();
        var ok = await _repo.UpdateAsync(update with { UpdatedUtc = DateTime.UtcNow });
        if (!ok) return StatusCode(500);
        // Optionally broadcast update
        await _hub.Clients.All.SendAsync("MessageUpdated", update);
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var ok = await _repo.DeleteAsync(id);
        if (!ok) return NotFound();
        await _hub.Clients.All.SendAsync("MessageDeleted", id);
        return NoContent();
    }
}