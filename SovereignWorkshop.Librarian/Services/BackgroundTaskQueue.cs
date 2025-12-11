using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Librarian.Services
{
    // Channel-backed background queue for enqueuing delegates.
    public class BackgroundTaskQueue : IBackgroundTaskQueue, IDisposable
    {
        private readonly Channel<Func<CancellationToken, Task>> _channel;
        private readonly ConcurrentQueue<string> _recentErrors = new();
        private readonly IServiceProvider _serviceProvider;
        private bool _disposed;

        public BackgroundTaskQueue(IServiceProvider serviceProvider, int capacity = 1024)
        {
            _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
            // Bounded channel to avoid unbounded memory growth in pathological cases.
            var options = new BoundedChannelOptions(capacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            };
            _channel = Channel.CreateBounded<Func<CancellationToken, Task>>(options);
        }

        // Enqueue work that needs a scoped IServiceProvider. The queue will create a scope when running it.
        public async Task EnqueueScopedAsync(Func<IServiceProvider, CancellationToken, Task> work)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));

            // Wrap the scoped work into the channel's delegate shape.
            Func<CancellationToken, Task> wrapper = async (ct) =>
            {
                using var scope = _serviceProvider.CreateScope();
                try
                {
                    await work(scope.ServiceProvider, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Surface the exception into the queue's error buffer for diagnostics, but do not rethrow to avoid crashing the worker.
                    ReportError(ex);
                    throw;
                }
            };

            await _channel.Writer.WriteAsync(wrapper).ConfigureAwait(false);
        }

        public async Task EnqueueAsync(Func<CancellationToken, Task> work)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));
            await _channel.Writer.WriteAsync(work).ConfigureAwait(false);
        }

        // Called by hosted worker to read the next work item; returns null if channel completed or cancelled.
        public Task<Func<CancellationToken, Task>?> DequeueAsync(CancellationToken cancellationToken)
        {
            return ReadAsync(cancellationToken);
        }

        private async Task<Func<CancellationToken, Task>?> ReadAsync(CancellationToken cancellationToken)
        {
            try
            {
                var item = await _channel.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                return item;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (ChannelClosedException)
            {
                return null;
            }
        }

        // Expose whether queue is empty (diagnostics)
        public bool IsEmpty => _channel.Reader.Count == 0;

        // Return number of queued items (diagnostics)
        public int GetQueuedCount() => _channel.Reader.Count;

        // Report simple error (implement as logging sink in your real code; minimal here).
        // Stores a recent error message in an in-memory bounded queue for diagnostics.
        public void ReportError(Exception ex)
        {
            try
            {
                var msg = ex?.ToString() ?? "<null>";
                // Keep recent errors limited; ConcurrentQueue doesn't have Trim, so we enqueue and then trim below.
                _recentErrors.Enqueue(msg);

                // Keep recent errors bounded to ~200 entries
                while (_recentErrors.Count > 200 && _recentErrors.TryDequeue(out _)) { }
            }
            catch { /* swallow */ }
        }

        public IEnumerable<string> GetRecentErrors()
        {
            return _recentErrors.ToArray();
        }

        public void ClearRecentErrors()
        {
            while (_recentErrors.TryDequeue(out _)) { }
        }

        // Allow callers to wait until queue becomes empty or cancellation requested.
        // This polls with a small delay to avoid busy-waiting.
        public async Task WaitForEmptyAsync(CancellationToken cancellationToken)
        {
            // Fast-path: if already empty return immediately.
            if (IsEmpty) return;

            while (!cancellationToken.IsCancellationRequested)
            {
                if (IsEmpty) return;
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }

            // If cancelled, throw to inform caller
            cancellationToken.ThrowIfCancellationRequested();
        }

        // Allow graceful completion by letting writers complete the channel.
        public void Complete()
        {
            _channel.Writer.TryComplete();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _channel.Writer.TryComplete(); }
            catch
            {
                // ignored
            }
        }
    }
}