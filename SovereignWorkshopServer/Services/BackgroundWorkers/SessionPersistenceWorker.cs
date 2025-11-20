using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Utils.BackgroundQueue;

namespace SovereignWorkshopServer.Services.BackgroundWorkers;

// Background worker that executes queued persistence actions.
// Keeps the controller code simple: enqueue actions that accept CancellationToken.
public class SessionPersistenceWorker : BackgroundService
{
    private readonly IBackgroundTaskQueue _queue;
    private readonly ILogger<SessionPersistenceWorker> _logger;

    public SessionPersistenceWorker(IBackgroundTaskQueue queue, ILogger<SessionPersistenceWorker> logger)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("SessionPersistenceWorker started.");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var work = await _queue.DequeueAsync(stoppingToken).ConfigureAwait(false);
                if (work == null) continue;
                
                _logger.LogDebug("SessionPersistenceWorker: dequeued a work item; executing now.");

                // Execute the work with the service cancellation token.
                try
                {
                    _logger.LogTrace("SessionPersistenceWorker: invoking work item.");
                    await work(stoppingToken).ConfigureAwait(false);
                    _logger.LogTrace("SessionPersistenceWorker: work item completed successfully.");
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    // Respect shutdown - stop processing gracefully.
                    _logger.LogInformation("SessionPersistenceWorker: work cancelled due to shutdown.");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SessionPersistenceWorker: background persistence action failed.");
                    // Record the error in the queue's recent-error buffer for monitoring.
                    try { _queue.ReportError(ex); } catch { /* swallow */ }
                    // Do not rethrow — continue processing next items. Consider adding retry policies here.
                }
            }
            catch (OperationCanceledException)
            {
                // shutting down
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SessionPersistenceWorker loop failed unexpectedly; continuing.");
                try { _queue.ReportError(ex); } catch { /* swallow */ }
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
            }
        }

        _logger.LogInformation("SessionPersistenceWorker: shutdown requested; waiting for queue to drain.");

        try
        {
            // Give up to 30 seconds for queued work to finish during shutdown; adjust as needed.
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            await _queue.WaitForEmptyAsync(cts.Token).ConfigureAwait(false);
            _logger.LogInformation("SessionPersistenceWorker: queue drained during shutdown.");
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("SessionPersistenceWorker: shutdown waited but queue did not fully drain in time.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SessionPersistenceWorker: error while waiting for queue drain.");
        }

        _logger.LogInformation("SessionPersistenceWorker stopping.");
    }
}