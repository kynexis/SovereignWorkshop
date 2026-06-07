using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using SovereignWorkshop.Adapters.Converters;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Models;

namespace SovereignWorkshop.Server.Controllers;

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

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var ok = await _repo.DeleteAsync(id);
        if (!ok) return NotFound();
        await _hub.Clients.All.SendAsync("MessageDeleted", id);
        return NoContent();
    }
}