using System.Collections.Concurrent;
using System.Threading.Channels;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshopServer.Utils.BackgroundQueue;

// Bounded, thread-safe background queue. If capacity is null, it's unbounded.
public sealed class BackgroundTaskQueue : IBackgroundTaskQueue, IDisposable
{
    private readonly Channel<Func<CancellationToken, Task>> _queue;
    private readonly CancellationTokenSource _cts = new();
    // Track pending work items so callers / monitoring can read a quick count.
    private int _pendingCount;
    
    // Recent errors buffer (simple ring). Stores text messages; most recent are at the tail.
    private readonly ConcurrentQueue<string> _recentErrors = new();
    private readonly int _recentErrorCapacity = 50;

    public BackgroundTaskQueue(int? capacity = null)
    {
        var options = new BoundedChannelOptions(capacity ?? int.MaxValue)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        };
        _queue = Channel.CreateBounded<Func<CancellationToken, Task>>(options);
        _pendingCount = 0;
    }

    // Accepts a work item and returns when it has been written into the channel (or the write was cancelled).
    public async Task EnqueueAsync(Func<CancellationToken, Task> workItem)
    {
        if (workItem == null) throw new ArgumentNullException(nameof(workItem));
        // Increment BEFORE writing so counts reflect items accepted even if the channel write blocks a bit.
        Interlocked.Increment(ref _pendingCount);
        try
        {
            await _queue.Writer.WriteAsync(workItem, _cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // If write failed, decrement the counter to stay consistent.
            Interlocked.Decrement(ref _pendingCount);
            throw;
        }
    }

    // Record an exception to the in-memory recent-errors buffer (thread-safe).
    public void ReportError(Exception ex)
    {
        try
        {
            if (ex == null) return;
            var text = $"[{DateTime.UtcNow:O}] {ex.GetType().Name}: {ex.Message}";
            _recentErrors.Enqueue(text);
            // Trim to capacity
            while (_recentErrors.Count > _recentErrorCapacity && _recentErrors.TryDequeue(out _))
            {
            }
        }
        catch
        {
            // best-effort: swallow to avoid secondary failures
        }
    }

    // Return snapshot of recent errors (most recent first)
    public IEnumerable<string> GetRecentErrors()
    {
        // Return a reversed snapshot so caller sees most recent first.
        var arr = _recentErrors.ToArray();
        Array.Reverse(arr);
        return arr;
    }

    // Clear the recent-errors buffer.
    public void ClearRecentErrors()
    {
        try
        {
            while (_recentErrors.TryDequeue(out _))
            {
            }
        }
        catch
        {
            // best-effort: swallow
        }
    }
    
    public async Task<Func<CancellationToken, Task>?> DequeueAsync(CancellationToken cancellationToken)
    {
        try
        {
            var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
            // ReadAsync will wait for an item or throw OperationCanceledException on cancellation.
            var item = await _queue.Reader.ReadAsync(linked.Token).ConfigureAwait(false);
            // Decrement pending count now that worker has taken responsibility for the item.
            Interlocked.Decrement(ref _pendingCount);
            return item;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public int GetQueuedCount() => Volatile.Read(ref _pendingCount);

    // Wait until queue is empty or cancellation requested.
    // This polls the _pendingCount with small delays to avoid complex channel introspection.
    public async Task WaitForEmptyAsync(CancellationToken cancellationToken)
    {
        while (Volatile.Read(ref _pendingCount) > 0)
        {
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        _cts.Dispose();
    }
}