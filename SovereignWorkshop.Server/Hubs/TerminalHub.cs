using Porta.Pty;

namespace SovereignWorkshop.Server.Hubs;

public class TerminalHub : Hub
{
    private readonly ILogger<TerminalHub> _logger;
    private readonly string _workspaceRoot;
    private readonly TerminalSessionManager _sessionManager;
    private readonly IHubContext<TerminalHub> _hubContext;

    public TerminalHub(
        ILogger<TerminalHub> logger, 
        string workspaceRoot, 
        TerminalSessionManager sessionManager,
        IHubContext<TerminalHub> hubContext)
    {
        _logger = logger;
        _workspaceRoot = workspaceRoot;
        _sessionManager = sessionManager;
        _hubContext = hubContext;
    }

    public override async Task OnConnectedAsync()
    {
        var connectionId = Context.ConnectionId;
        _logger.LogInformation("Terminal connected: {ConnectionId}", connectionId);

        IPtyConnection pty;
        try
        {
            pty = await PtyProvider.SpawnAsync(new PtyOptions
            {
                Name = $"terminal-{connectionId}",
                App = "bash",
                CommandLine = Array.Empty<string>(),
                Cwd = _workspaceRoot,
                Cols = 80,
                Rows = 24,
            }, Context.ConnectionAborted).ConfigureAwait(false);

            _logger.LogInformation("PTY spawned: PID {Pid}, Cwd {Cwd}, ReaderStream={ReaderType}, WriterStream={WriterType}",
                pty.Pid, _workspaceRoot, pty.ReaderStream.GetType().Name, pty.WriterStream.GetType().Name);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to spawn PTY for {ConnectionId}", connectionId);
            await Clients.Caller.SendAsync("ptyError", $"Failed to start shell: {ex.Message}").ConfigureAwait(false);
            await base.OnConnectedAsync().ConfigureAwait(false);
            return;
        }

        var readCts = CancellationTokenSource.CreateLinkedTokenSource(Context.ConnectionAborted);
        _sessionManager.RegisterSession(connectionId, pty, readCts);

        pty.ProcessExited += (sender, e) => OnPtyExited(connectionId, pty.ExitCode);

        _ = Task.Run(async () =>
        {
            try
            {
                await ReadPtyLoop(pty, connectionId, readCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Fatal error in background PTY reader task for {ConnectionId}", connectionId);
            }
        });

        await base.OnConnectedAsync().ConfigureAwait(false);
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        _logger.LogInformation("Terminal disconnected: {ConnectionId}", Context.ConnectionId);
        CleanupSession(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    public async Task SendData(string? base64Data)
    {
        try
        {
            var connectionId = Context.ConnectionId;
            if (string.IsNullOrEmpty(base64Data))
            {
                _logger.LogWarning("SendData called with null or empty data for {ConnectionId}", connectionId);
                return;
            }

            if (_sessionManager == null)
            {
                throw new HubException("Session manager is not initialized.");
            }

            var session = _sessionManager.GetSession(connectionId);
            if (session == null)
            {
                _logger.LogWarning("SendData called but PTY session is null for {ConnectionId}", connectionId);
                throw new HubException("PTY session not found. Shell may have exited.");
            }

            if (session.Pty?.WriterStream == null)
            {
                throw new HubException("PTY writer stream is not available.");
            }

            var data = Convert.FromBase64String(base64Data);
            await session.Pty.WriterStream.WriteAsync(data, 0, data.Length).ConfigureAwait(false);
            await session.Pty.WriterStream.FlushAsync().ConfigureAwait(false);
        }
        catch (HubException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to write to PTY for {ConnectionId}", Context.ConnectionId);
            throw new HubException($"Internal server error: {ex.Message}");
        }
    }

    public void ResizeTerminal(int cols, int rows)
    {
        try
        {
            var connectionId = Context.ConnectionId;
            if (_sessionManager == null) return;

            var session = _sessionManager.GetSession(connectionId);
            if (session == null || session.Pty == null) return;

            session.Pty.Resize(cols, rows);
            _logger.LogDebug("PTY resized to {Cols}x{Rows} for {ConnectionId}", cols, rows, connectionId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resize PTY for {ConnectionId}", Context.ConnectionId);
        }
    }

    private async Task ReadPtyLoop(IPtyConnection pty, string connectionId, CancellationToken ct)
    {
        _logger.LogDebug("PTY read loop entered for {ConnectionId}", connectionId);
        var buffer = new byte[4096];
        try
        {
            _logger.LogDebug("PTY read loop started for {ConnectionId}", connectionId);
            int readCount = 0;
            while (!ct.IsCancellationRequested)
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(TimeSpan.FromSeconds(30));

                int bytesRead;
                try
                {
                    bytesRead = await pty.ReaderStream.ReadAsync(buffer, 0, buffer.Length, readCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    continue;
                }

                if (bytesRead == 0)
                {
                    _logger.LogDebug("PTY read loop ended (0 bytes) for {ConnectionId}", connectionId);
                    break;
                }

                readCount++;
                _logger.LogDebug("PTY read #{ReadCount}: {Bytes} bytes for {ConnectionId}", readCount, bytesRead, connectionId);
                var base64 = Convert.ToBase64String(buffer, 0, bytesRead);

                await _hubContext.Clients.Client(connectionId).SendAsync("ptyData", base64, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("PTY read loop cancelled for {ConnectionId}", connectionId);
        }

        try
        {
            await _hubContext.Clients.Client(connectionId).SendAsync("ptyExited", $"Shell exited with code {pty.ExitCode}").ConfigureAwait(false);
        }
        catch
        {
            // Connection already closed
        }
    }

    private void OnPtyExited(string connectionId, int exitCode)
    {
        _logger.LogInformation("PTY exited: {ExitCode} for {ConnectionId}", exitCode, connectionId);
        try
        {
            _ = _hubContext.Clients.Client(connectionId).SendAsync("ptyExited", $"Shell exited with code {exitCode}");
        }
        catch
        {
            // Connection already closed
        }
        CleanupSession(connectionId);
    }

    private void CleanupSession(string connectionId)
    {
        var session = _sessionManager.RemoveSession(connectionId);
        if (session != null)
        {
            try
            {
                session.ReadCts.Cancel();
                session.ReadCts.Dispose();
            }
            catch { }

            try
            {
                session.Pty.Dispose();
            }
            catch { }
        }
    }
}