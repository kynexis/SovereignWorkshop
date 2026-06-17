using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Services;

namespace SovereignWorkshop.Server.Hubs;

public class TerminalHub : Hub
{
    readonly TerminalWriteBuffer _writeBuffer;
    readonly TabCompletionService _tabCompletion;
    readonly ILogger<TerminalHub> _logger;
    string? _sessionId;

    public TerminalHub(
        TerminalWriteBuffer writeBuffer,
        TabCompletionService tabCompletion,
        ILogger<TerminalHub> logger)
    {
        _writeBuffer = writeBuffer;
        _tabCompletion = tabCompletion;
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        _writeBuffer.EnsureBuffer(Context.ConnectionId);
        _logger.LogInformation("Terminal connected: {ConnectionId}", Context.ConnectionId);
        await Clients.Caller.SendAsync("TerminalWrite", "\n\x1b[32mSovereign Terminal\x1b[0m — type /help for commands.\n").ConfigureAwait(false);
        await base.OnConnectedAsync().ConfigureAwait(false);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _writeBuffer.DisposeConnection(Context.ConnectionId);
        _logger.LogDebug("Terminal disconnected: {ConnectionId}", Context.ConnectionId);
        await base.OnDisconnectedAsync(exception).ConfigureAwait(false);
    }

    public async Task JoinSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            await Clients.Caller.SendAsync("Notification", "Session ID is required.").ConfigureAwait(false);
            return;
        }

        _sessionId = sessionId;
        _logger.LogDebug("Terminal {Conn} joined session {SessionId}", Context.ConnectionId, sessionId);
        await Clients.Caller.SendAsync("PromptChanged", $"[{sessionId}] $ ").ConfigureAwait(false);
    }

    public async Task SendInput(string rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return;
        }

        _logger.LogDebug("Terminal input: '{Input}' from {Conn}", rawInput, Context.ConnectionId);

        var httpContext = Context.GetHttpContext();
        var scopedRouter = httpContext?.RequestServices.GetService<ICommandRouter>();

        if (scopedRouter == null)
        {
            await Clients.Caller.SendAsync("TerminalWrite", "Error: command router unavailable.\n").ConfigureAwait(false);
            return;
        }

        var context = new CommandContext
        {
            SessionId = _sessionId ?? string.Empty,
            SessionUuid = Guid.TryParse(_sessionId, out var guid) ? guid : (Guid?)null
        };

        CommandResult? result;
        try
        {
            result = await scopedRouter.TryExecuteAsync(rawInput, context, Context.ConnectionAborted).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Command execution failed for {Conn}", Context.ConnectionId);
            _writeBuffer.Write(Context.ConnectionId, $"Error: {ex.Message}\n");
            return;
        }

        if (result == null)
        {
            _writeBuffer.Write(Context.ConnectionId, $"Unrecognized command or not a command. Type /help for available commands.\n");
            return;
        }

        if (result.Success && !string.IsNullOrEmpty(result.Output))
        {
            _writeBuffer.Write(Context.ConnectionId, result.Output + "\n");
        }
        else if (!result.Success && !string.IsNullOrEmpty(result.Error))
        {
            _writeBuffer.Write(Context.ConnectionId, $"\x1b[31m{result.Error}\x1b[0m\n");
        }
        else
        {
            _writeBuffer.Write(Context.ConnectionId, "Command executed.\n");
        }
    }

    public async Task RequestCompletion(string buffer)
    {
        var completion = _tabCompletion.GetCompletion(buffer);

        if (completion != null)
        {
            await Clients.Caller.SendAsync("Completion", new[] { completion }).ConfigureAwait(false);
        }
    }
}
