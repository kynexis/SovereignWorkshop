using System.Collections.Concurrent;
using Porta.Pty;

namespace SovereignWorkshop.Server.Hubs;

public class TerminalSession
{
    public required string ConnectionId { get; set; }
    public required IPtyConnection Pty { get; set; }
    public required CancellationTokenSource ReadCts { get; set; }
}

public class TerminalSessionManager
{
    readonly ConcurrentDictionary<string, TerminalSession> _sessions = new();

    public void RegisterSession(string connectionId, IPtyConnection pty, CancellationTokenSource cts)
    {
        _sessions[connectionId] = new TerminalSession
        {
            ConnectionId = connectionId,
            Pty = pty,
            ReadCts = cts,
        };
    }

    public TerminalSession? GetSession(string connectionId)
    {
        _sessions.TryGetValue(connectionId, out var session);
        return session;
    }

    public TerminalSession? RemoveSession(string connectionId)
    {
        _sessions.TryRemove(connectionId, out var session);
        return session;
    }
}
