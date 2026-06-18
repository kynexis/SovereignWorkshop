using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Services;

namespace SovereignWorkshop.Server.Hubs;

public class TerminalHub : Hub
{
    readonly TerminalWriteBuffer _writeBuffer;
    readonly TabCompletionService _tabCompletion;
    readonly ICommandRouter _commandRouter;
    readonly IQuestionService _questionService;
    readonly ILogger<TerminalHub> _logger;
    string? _sessionId;
    bool _awaitingQuestion;

    public TerminalHub(
        TerminalWriteBuffer writeBuffer,
        TabCompletionService tabCompletion,
        ICommandRouter commandRouter,
        IQuestionService questionService,
        ILogger<TerminalHub> logger)
    {
        _writeBuffer = writeBuffer;
        _tabCompletion = tabCompletion;
        _commandRouter = commandRouter;
        _questionService = questionService;
        _logger = logger;
    }

    private string GetPrompt()
    {
        if (_awaitingQuestion)
        {
            return "\x1b[33m[Observer] > \x1b[0m";
        }
        return string.IsNullOrWhiteSpace(_sessionId) ? "$ " : $"[{_sessionId}] $ ";
    }

    private void SendWrite(string text)
    {
        _writeBuffer.Write(Context.ConnectionId, text);
    }

    public override async Task OnConnectedAsync()
    {
        _writeBuffer.EnsureBuffer(Context.ConnectionId);
        _logger.LogInformation("Terminal connected: {ConnectionId}", Context.ConnectionId);
        SendWrite($"\n\x1b[32mSovereign Terminal\x1b[0m — type /help for commands.\n{GetPrompt()}");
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
        SendWrite($"\r\nJoined session: {sessionId}\r\n{prompt}");
    }

    public Task DisplayQuestion(string targetSessionId, string question)
    {
        if (_sessionId != targetSessionId)
        {
            return Task.CompletedTask;
        }

        _awaitingQuestion = true;
        _logger.LogInformation("Terminal {Conn} displaying question for session {SessionId}", Context.ConnectionId, targetSessionId);
        SendWrite($"\n\x1b[33m[Observer]\x1b[0m {question}\n{GetPrompt()}");
        return Task.CompletedTask;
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

            if (_awaitingQuestion && !string.IsNullOrWhiteSpace(_sessionId))
            {
                await _questionService.CompleteQuestionAsync(_sessionId, rawInput).ConfigureAwait(false);
                _awaitingQuestion = false;
                _logger.LogInformation("Question answered for session {SessionId}: {Answer}", _sessionId, rawInput);
                SendWrite($"\n\x1b[32m[Answer submitted]\x1b[0m\n{GetPrompt()}");
                await Clients.Caller.SendAsync("promptChanged", GetPrompt()).ConfigureAwait(false);
                return;
            }

            if (_commandRouter == null)
            {
                SendWrite($"Error: command router unavailable.\n{GetPrompt()}");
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
                SendWrite($"Error: {ex.Message}\n{GetPrompt()}");
                return;
            }

            var prompt = GetPrompt();

            if (result == null)
            {
                SendWrite($"Unrecognized command or not a command. Type /help for available commands.\n{prompt}");
                return;
            }

            if (result.Success && !string.IsNullOrEmpty(result.Output))
            {
                SendWrite(result.Output + "\n" + prompt);
            }
            else if (!result.Success && !string.IsNullOrEmpty(result.Error))
            {
                SendWrite($"\x1b[31m{result.Error}\x1b[0m\n" + prompt);
            }
            else
            {
                SendWrite("Command executed.\n" + prompt);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SendInput failed for {Conn}", Context.ConnectionId);
            SendWrite($"Error: {ex.Message}\n{GetPrompt()}");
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