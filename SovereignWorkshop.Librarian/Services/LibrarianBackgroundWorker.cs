using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SovereignWorkshop.Librarian.Services
{
    // Hosted background worker that runs the LibrarianService queue loop for the app lifetime.
    public class LibrarianBackgroundWorker : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<LibrarianBackgroundWorker> _logger;

        public LibrarianBackgroundWorker(IServiceProvider serviceProvider, ILogger<LibrarianBackgroundWorker> logger)
        {
            _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("LibrarianBackgroundWorker starting.");

            // Loop so when the scoped service returns (e.g. transient error) we can recreate a fresh scope+service and continue.
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _serviceProvider.CreateScope();
                    var librarian = scope.ServiceProvider.GetRequiredService<ILibrarianService>();

                    // This call will run until cancellation is requested or an OperationCanceledException is thrown.
                    await librarian.ProcessQueueAsync(stoppingToken).ConfigureAwait(false);

                    // If the loop returns normally (no cancellation), briefly wait before re-creating scope.
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Graceful shutdown
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "LibrarianBackgroundWorker encountered an exception. Will retry after brief delay.");
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }

            _logger.LogInformation("LibrarianBackgroundWorker stopping.");
        }
    }
}