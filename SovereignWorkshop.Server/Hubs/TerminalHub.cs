using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Services;

namespace SovereignWorkshop.Server.Hubs;

public class TerminalHub : Hub
{
    readonly TerminalWriteBuffer _writeBuffer;
    readonly TabCompletionService _tabCompletion;
    readonly ICommandRouter _commandRouter; // Inject directly
    readonly ILogger<TerminalHub> _logger;
    string? _sessionId;

    public TerminalHub(
        TerminalWriteBuffer writeBuffer,
        TabCompletionService tabCompletion,
        ICommandRouter commandRouter, // Resolve via dependency injection
        ILogger<TerminalHub> logger)
    {
        _writeBuffer = writeBuffer;
        _tabCompletion = tabCompletion;
        _commandRouter = commandRouter;
        _logger = logger;
    }

    private string GetPrompt()
    {
        return string.IsNullOrWhiteSpace(_sessionId) ? "$ " : $"[{_sessionId}] $ ";
    }

    private async Task SendWriteAsync(string text)
    {
        try
        {
            await Clients.Caller.SendAsync("terminalWrite", text).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SendWriteAsync failed for {ConnectionId}", Context.ConnectionId);
        }
    }

    public override async Task OnConnectedAsync()
    {
        _writeBuffer.EnsureBuffer(Context.ConnectionId);
        _logger.LogInformation("Terminal connected: {ConnectionId}", Context.ConnectionId);
        await SendWriteAsync($"\n\x1b[32mSovereign Terminal\x1b[0m — type /help for commands.\n{GetPrompt()}").ConfigureAwait(false);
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
            await Clients.Caller.SendAsync("notification", "Session ID is required.").ConfigureAwait(false);
            return;
        }

        _sessionId = sessionId;
        _logger.LogDebug("Terminal {Conn} joined session {SessionId}", Context.ConnectionId, sessionId);
        
        var prompt = GetPrompt();
        await Clients.Caller.SendAsync("promptChanged", prompt).ConfigureAwait(false);
        await SendWriteAsync($"\r\nJoined session: {sessionId}\r\n{prompt}").ConfigureAwait(false);
    }

    public async Task SendInput(string rawInput)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(rawInput))
            {
                return;
            }

            _logger.LogDebug("Terminal input: '{Input}' from {Conn}", rawInput, Context.ConnectionId);

            if (_commandRouter == null)
            {
                await SendWriteAsync($"Error: command router unavailable.\n{GetPrompt()}").ConfigureAwait(false);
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
                result = await _commandRouter.TryExecuteAsync(rawInput, context, Context.ConnectionAborted).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Command execution failed for {Conn}", Context.ConnectionId);
                await SendWriteAsync($"Error: {ex.Message}\n{GetPrompt()}").ConfigureAwait(false);
                return;
            }

            var prompt = GetPrompt();

            if (result == null)
            {
                await SendWriteAsync($"Unrecognized command or not a command. Type /help for available commands.\n{prompt}").ConfigureAwait(false);
                return;
            }

            if (result.Success && !string.IsNullOrEmpty(result.Output))
            {
                await SendWriteAsync(result.Output + "\n" + prompt).ConfigureAwait(false);
            }
            else if (!result.Success && !string.IsNullOrEmpty(result.Error))
            {
                await SendWriteAsync($"\x1b[31m{result.Error}\x1b[0m\n" + prompt).ConfigureAwait(false);
            }
            else
            {
                await SendWriteAsync("Command executed.\n" + prompt).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SendInput failed for {Conn}", Context.ConnectionId);
            await SendWriteAsync($"Error: {ex.Message}\n{GetPrompt()}").ConfigureAwait(false);
        }
    }

    public async Task RequestCompletion(string buffer)
    {
        var completion = _tabCompletion.GetCompletion(buffer);

        if (completion != null)
        {
            await Clients.Caller.SendAsync("completion", new[] { completion }).ConfigureAwait(false);
        }
    }
}