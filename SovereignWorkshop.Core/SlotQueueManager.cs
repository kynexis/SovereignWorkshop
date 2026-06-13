using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace SovereignWorkshop.Core
{
    // Per-slot queue manager: each slot has two bounded channels (high/normal) and a single consumer Task.
    // High-priority items are drained before normal items. Each slot worker runs sequentially.
    public class SlotQueueManager : ISlotQueueManager
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<SlotQueueManager> _logger;
        private readonly ConcurrentDictionary<int, SlotState> _slots = new();
        private readonly int _highCapacity;
        private readonly int _normalCapacity;
        private bool _disposed;

        private record SlotState(
            Channel<Func<CancellationToken, Task>> High,
            Channel<Func<CancellationToken, Task>> Normal,
            CancellationTokenSource Cts,
            Task Worker);

        public SlotQueueManager(IServiceProvider serviceProvider, ILogger<SlotQueueManager> logger,
            int highCapacity = 128, int normalCapacity = 1024)
        {
            _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _highCapacity = Math.Max(1, highCapacity);
            _normalCapacity = Math.Max(1, normalCapacity);
        }

        public Task EnqueueAsync(int slotId, Func<CancellationToken, Task> work, SlotQueuePriority priority = SlotQueuePriority.Normal, CancellationToken cancellationToken = default)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));
            EnsureSlot(slotId);

            var state = _slots[slotId];
            var writer = priority == SlotQueuePriority.High ? state.High.Writer : state.Normal.Writer;
            return writer.WriteAsync(work, cancellationToken).AsTask();
        }

        public Task EnqueueScopedAsync(int slotId, Func<IServiceProvider, CancellationToken, Task> scopedWork, SlotQueuePriority priority = SlotQueuePriority.Normal, CancellationToken cancellationToken = default)
        {
            if (scopedWork == null) throw new ArgumentNullException(nameof(scopedWork));

            // wrap scopedWork into the channel's signature
            Func<CancellationToken, Task> wrapper = async ct =>
            {
                using var scope = _serviceProvider.CreateScope();
                await scopedWork(scope.ServiceProvider, ct).ConfigureAwait(false);
            };

            return EnqueueAsync(slotId, wrapper, priority, cancellationToken);
        }

        public async Task<T> EnqueueWithResultAsync<T>(int slotId, Func<CancellationToken, Task<T>> work, SlotQueuePriority priority = SlotQueuePriority.Normal, CancellationToken cancellationToken = default)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

            Func<CancellationToken, Task> wrapper = async ct =>
            {
                try
                {
                    var result = await work(ct).ConfigureAwait(false);
                    tcs.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            };

            await EnqueueAsync(slotId, wrapper, priority, cancellationToken).ConfigureAwait(false);
            return await tcs.Task.ConfigureAwait(false);
        }

        public int GetQueueLength(int slotId)
        {
            if (_slots.TryGetValue(slotId, out var state))
            {
                return state.High.Reader.Count + state.Normal.Reader.Count;
            }
            return 0;
        }

        public bool IsSlotRegistered(int slotId) => _slots.ContainsKey(slotId);

        private void EnsureSlot(int slotId)
        {
            _slots.GetOrAdd(slotId, id =>
            {
                var highOptions = new BoundedChannelOptions(_highCapacity)
                {
                    SingleReader = true,
                    SingleWriter = false,
                    FullMode = BoundedChannelFullMode.Wait
                };
                var normalOptions = new BoundedChannelOptions(_normalCapacity)
                {
                    SingleReader = true,
                    SingleWriter = false,
                    FullMode = BoundedChannelFullMode.Wait
                };

                var high = Channel.CreateBounded<Func<CancellationToken, Task>>(highOptions);
                var normal = Channel.CreateBounded<Func<CancellationToken, Task>>(normalOptions);
                var cts = new CancellationTokenSource();

                var worker = Task.Run(() => SlotWorkerLoopAsync(id, high, normal, cts.Token), CancellationToken.None);

                _logger.LogInformation("SlotQueueManager: created slot queue for slot {SlotId} (highCap={High}, normalCap={Normal})", id, _highCapacity, _normalCapacity);

                return new SlotState(high, normal, cts, worker);
            });
        }

        private async Task SlotWorkerLoopAsync(int slotId, Channel<Func<CancellationToken, Task>> high, Channel<Func<CancellationToken, Task>> normal, CancellationToken token)
        {
            _logger.LogInformation("SlotQueueManager: slot worker {SlotId} starting.", slotId);
            try
            {
                var highReader = high.Reader;
                var normalReader = normal.Reader;
                while (!token.IsCancellationRequested)
                {
                    Func<CancellationToken, Task>? work = null;

                    // Prefer high-priority items without awaiting normal channel when high has items.
                    if (highReader.TryRead(out work))
                    {
                        // got high-priority work
                    }
                    else if (normalReader.TryRead(out work))
                    {
                        // got normal-priority work
                    }
                    else
                    {
                        // Wait for either channel to have data. Capture tasks once so comparisons work reliably.
                        var highAvailableTask = highReader.WaitToReadAsync(token).AsTask();
                        var normalAvailableTask = normalReader.WaitToReadAsync(token).AsTask();

                        var winner = await Task.WhenAny(highAvailableTask, normalAvailableTask).ConfigureAwait(false);

                        if (winner == highAvailableTask)
                        {
                            // high became available first (or already available) - try to read it
                            if (highReader.TryRead(out work))
                            {
                                _logger.LogDebug("SlotQueueManager: slot {SlotId} dequeued HIGH work.", slotId);
                            }
                        }
                        else
                        {
                            // normal became available first - try to read it
                            if (normalReader.TryRead(out work))
                            {
                                _logger.LogDebug("SlotQueueManager: slot {SlotId} dequeued NORMAL work.", slotId);
                            }
                            else
                            {
                                // As a final attempt, check high again (favor high if it was inserted between Wait and TryRead)
                                if (highReader.TryRead(out work))
                                {
                                    _logger.LogDebug("SlotQueueManager: slot {SlotId} dequeued HIGH work (after normal check).", slotId);
                                }
                            }
                        }
                    }

                    if (work == null)
                    {
                        // No work observed (likely cancellation or spurious), pause briefly and continue
                        await Task.Delay(50, token).ConfigureAwait(false);
                        continue;
                    }

                    try
                    {
                        // Execute the work with a linked cancellation token so it respects slot shutdown.
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
                        _logger.LogDebug("SlotQueueManager: slot {SlotId} executing work.", slotId);
                        await work(linked.Token).ConfigureAwait(false);
                        _logger.LogDebug("SlotQueueManager: slot {SlotId} completed work.", slotId);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        _logger.LogInformation("SlotQueueManager: slot {SlotId} worker cancelled during work execution.", slotId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "SlotQueueManager: slot {SlotId} worker task threw an exception.", slotId);
                        // swallow and continue processing next item
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // expected on shutdown
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SlotQueueManager: slot {SlotId} worker crashed unexpectedly.", slotId);
            }
            finally
            {
                _logger.LogInformation("SlotQueueManager: slot worker {SlotId} stopping.", slotId);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            foreach (var kv in _slots)
            {
                try
                {
                    kv.Value.Cts.Cancel();
                    // Complete the channels to unblock readers
                    kv.Value.High.Writer.TryComplete();
                    kv.Value.Normal.Writer.TryComplete();
                }
                catch { /* ignore */ }
            }

            // Optionally wait for workers to finish (best-effort, non-blocking)
            Task.Run(async () =>
            {
                try
                {
                    var tasks = new List<Task>();
                    foreach (var kv in _slots)
                    {
                        if (kv.Value.Worker != null) tasks.Add(kv.Value.Worker);
                    }
                    await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(2000)).ConfigureAwait(false);
                }
                catch { /* ignore */ }
            }).GetAwaiter().GetResult();
        }
    }
}