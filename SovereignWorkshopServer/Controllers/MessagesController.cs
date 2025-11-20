using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Requests;
using SovereignWorkshopServer.Hubs;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Utils.Converters;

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
    public async Task<IActionResult> Create([FromBody] ClientRequestDto clientDto)
    {
        if (clientDto == null) return BadRequest();

        var dto = new ServerMessage
        {
            Id = Guid.NewGuid(),
            SessionId = Guid.TryParse(clientDto.sessionId, out var sessionIdGuid) ? sessionIdGuid : Guid.Empty,
            SemanticRole = string.IsNullOrWhiteSpace(clientDto.semanticRole) ? "User" : clientDto.semanticRole,
            Contents = clientDto.contents ?? new List<ServerMessageContentPart>(),
            GhostIdentity = clientDto.ghostIdentity,
            IsTransient = clientDto.isTransient,
            DoNotSummarize = clientDto.doNotSummarize,
            IsForModel = clientDto.isForModel,
            AttachmentBookmarks = clientDto.attachmentBookmarks != null
                ? new List<string>(clientDto.attachmentBookmarks)
                : null,
            // Preserve clientMessageId so it is persisted and echoed/broadcast consistently.
            ClientMessageId = string.IsNullOrWhiteSpace(clientDto.clientMessageId) ? null : clientDto.clientMessageId,
            // Normalize client-provided createdUtc into an explicit UTC DateTime.
            CreatedUtc = ParseClientCreatedUtcToUtc.Parse(clientDto.createdUtc)

        };
        var created = await _repo.CreateAsync(dto);

        // Broadcast to connected clients that a message was added
        try
        {
            // Include clientMessageId in the same signature position as other server broadcasts
            // so hub handlers always see the same parameter ordering.
            await _hub.Clients.All.SendAsync("MessageAdded", created, created.SessionId.ToString(), created.ClientMessageId);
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