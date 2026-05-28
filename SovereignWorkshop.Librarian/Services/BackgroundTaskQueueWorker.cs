using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Librarian.Services
{
    // Hosted worker that executes delegates enqueued into BackgroundTaskQueue.
    // Executes them sequentially, supports graceful shutdown and per-delegate cancellation.
    public class BackgroundTaskQueueWorker : BackgroundService
    {
        private readonly BackgroundTaskQueue _queue;
        private readonly ILogger<BackgroundTaskQueueWorker> _logger;

        public BackgroundTaskQueueWorker(IBackgroundTaskQueue queue, ILogger<BackgroundTaskQueueWorker> logger)
        {
            // We depend on our concrete BackgroundTaskQueue to expose DequeueAsync; cast is safe because we registered it.
            _queue = queue as BackgroundTaskQueue ?? throw new ArgumentException("IBackgroundTaskQueue must be BackgroundTaskQueue", nameof(queue));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("BackgroundTaskQueueWorker starting.");

            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    var work = await _queue.DequeueAsync(stoppingToken).ConfigureAwait(false);
                    if (work == null)
                    {
                        // channel closed or cancellation requested
                        break;
                    }

                    try
                    {
                        // Provide a linked token so the delegate can observe shutdown if necessary.
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                        await work(linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        _logger.LogInformation("BackgroundTaskQueueWorker: work cancelled due to shutdown.");
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "BackgroundTaskQueueWorker: queued work threw an exception.");
                        try { _queue.ReportError(ex); } catch { }
                        // continue processing next work item
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // expected on shutdown
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "BackgroundTaskQueueWorker: unexpected failure.");
            }
            finally
            {
                _logger.LogInformation("BackgroundTaskQueueWorker stopping.");
            }
        }

        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("BackgroundTaskQueueWorker stopping (StopAsync).");
            // signal completion so no new writes are accepted (optional)
            try { _queue.Complete(); } catch { }
            await base.StopAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}