using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Librarian.Data;

namespace SovereignWorkshop.Librarian.Services
{
    /// <summary>
    /// One-shot startup recovery that runs after the host begins and processes pending ArchivalDecision rows.
    /// Runs best-effort in background and does not block host startup.
    /// </summary>
    public class RecoveryHostedService : IHostedService
    {
        private readonly IServiceProvider _services;
        private readonly ILogger<RecoveryHostedService> _logger;

        public RecoveryHostedService(IServiceProvider services, ILogger<RecoveryHostedService> logger)
        {
            _services = services ?? throw new ArgumentNullException(nameof(services));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            // Fire-and-forget the recovery run so we don't block host startup.
            _ = RunRecoveryAsync(cancellationToken);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            // Nothing to do on shutdown for this one-shot service.
            return Task.CompletedTask;
        }

        private async Task RunRecoveryAsync(CancellationToken cancellationToken)
        {
            try
            {
                using var scope = _services.CreateScope();
                var logger = scope.ServiceProvider.GetRequiredService<ILogger<RecoveryHostedService>>();
                logger.LogInformation("RecoveryHostedService: starting background recovery of pending ArchivalDecisions.");

                var db = scope.ServiceProvider.GetRequiredService<LibrarianDbContext>();
                var librarian = scope.ServiceProvider.GetRequiredService<ILibrarianService>();

                // Query distinct RevelationItemIds for pending decisions (same criteria as before)
                var pendingIds = await db.ArchivalDecisions
                    .Where(ad => ad.Decision == "Pending" && ad.RevelationItemId != null)
                    .Select(ad => ad.RevelationItemId!.Value)
                    .Distinct()
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (pendingIds != null && pendingIds.Count > 0)
                {
                    logger.LogInformation("RecoveryHostedService: found {Count} pending decisions; invoking Layer1 evaluation (background).", pendingIds.Count);
                    try
                    {
                        // Run Layer1 evaluations; pass the cancellation token so host shutdown can cancel the work.
                        await librarian.EvaluateLayer1ForRevelationsAsync(pendingIds, collectionName: null, cancellationToken).ConfigureAwait(false);
                        logger.LogInformation("RecoveryHostedService: completed recovery for {Count} revelations.", pendingIds.Count);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        logger.LogInformation("RecoveryHostedService: recovery cancelled by shutdown.");
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "RecoveryHostedService: error while running recovery (continuing host).");
                    }
                }
                else
                {
                    logger.LogInformation("RecoveryHostedService: no pending ArchivalDecisions found.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RecoveryHostedService: failed to start recovery process.");
            }
        }
    }
}
