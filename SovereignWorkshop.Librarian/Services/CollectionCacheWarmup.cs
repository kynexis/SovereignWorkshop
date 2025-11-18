using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;

namespace SovereignWorkshop.Librarian.Services
{
    // Hosted service that runs once at startup to warm the LibrarianService collection id cache.
    public class CollectionCacheWarmup : IHostedService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<CollectionCacheWarmup> _logger;

        public CollectionCacheWarmup(IServiceProvider serviceProvider, ILogger<CollectionCacheWarmup> logger)
        {
            _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var librarian = scope.ServiceProvider.GetService<ILibrarianService>() as LibrarianService;
                if (librarian == null)
                {
                    _logger.LogInformation("CollectionCacheWarmup: ILibrarianService is not available from DI; skipping warmup.");
                    return;
                }

                await librarian.WarmCollectionCacheAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "CollectionCacheWarmup encountered an error during startup warmup.");
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}