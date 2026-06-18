using System.Collections.Concurrent;
using System.Threading;

namespace SovereignWorkshop.Server.Services;

public sealed class TerminalWriteBuffer : IDisposable
{
    static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(100);
    const int FlushThresholdBytes = 1024;

    readonly ConcurrentDictionary<string, ConnectionBuffer> _buffers = new();
    readonly Func<string, string, Task> _flushAction;
    readonly ILogger<TerminalWriteBuffer> _logger;

    public TerminalWriteBuffer(Func<string, string, Task> flushAction, ILogger<TerminalWriteBuffer> logger)
    {
        _flushAction = flushAction;
        _logger = logger;
    }

    public void EnsureBuffer(string connectionId)
    {
        _buffers.GetOrAdd(connectionId, _ => new ConnectionBuffer());
    }

    public void Write(string connectionId, string text)
    {
        if (!_buffers.TryGetValue(connectionId, out var buf))
        {
            _logger.LogWarning("TerminalWriteBuffer: no buffer for {ConnectionId}, dropping write ({Size} bytes)", connectionId, text.Length);
            return;
        }

        lock (buf.Lock)
        {
            buf.Size += text.Length;
            buf.Chunks.Add(text);
            _logger.LogDebug("TerminalWriteBuffer: queued {Size} bytes for {ConnectionId} (total {TotalSize})", text.Length, connectionId, buf.Size);

            if (buf.Size >= FlushThresholdBytes)
            {
                _logger.LogDebug("TerminalWriteBuffer: threshold flush for {ConnectionId}", connectionId);
                buf.Timer?.Dispose();
                buf.Timer = null;
                _ = FlushAsync(connectionId);
            }
            else if (buf.Timer == null)
            {
                _logger.LogDebug("TerminalWriteBuffer: timer flush scheduled for {ConnectionId} in {Interval}ms", connectionId, FlushInterval.TotalMilliseconds);
                buf.Timer = new Timer(_ => _ = FlushAsync(connectionId), null, FlushInterval, Timeout.InfiniteTimeSpan);
            }
        }
    }

    async Task FlushAsync(string connectionId)
    {
        var buf = _buffers.TryGetValue(connectionId, out var b) ? b : null;
        if (buf == null)
        {
            _logger.LogWarning("TerminalWriteBuffer: flush requested but no buffer for {ConnectionId}", connectionId);
            return;
        }

        string? combined;
        lock (buf.Lock)
        {
            if (buf.Chunks.Count == 0)
            {
                _logger.LogDebug("TerminalWriteBuffer: flush requested but buffer empty for {ConnectionId}", connectionId);
                return;
            }

            combined = string.Join("", buf.Chunks);
            buf.Chunks.Clear();
            buf.Size = 0;

            buf.Timer?.Dispose();
            buf.Timer = null;
        }

        if (!string.IsNullOrEmpty(combined))
        {
            _logger.LogDebug("TerminalWriteBuffer: flushing {Size} bytes to {ConnectionId}", combined.Length, connectionId);
            await _flushAction(connectionId, combined).ConfigureAwait(false);
        }
    }

    public void DisposeConnection(string connectionId)
    {
        if (_buffers.TryRemove(connectionId, out var buf))
        {
            buf.Timer?.Dispose();
        }
    }

    public void Dispose()
    {
        foreach (var kvp in _buffers)
        {
            kvp.Value.Timer?.Dispose();
        }

        _buffers.Clear();
    }

    sealed class ConnectionBuffer
    {
        public object Lock { get; } = new object();
        public List<string> Chunks { get; } = new List<string>();
        public int Size { get; set; }
        public Timer? Timer { get; set; }
    }
}
