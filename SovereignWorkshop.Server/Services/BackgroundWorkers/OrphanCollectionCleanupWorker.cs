using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Server.Data;

namespace SovereignWorkshop.Server.Services.BackgroundWorkers;

/* TODO: Consider changing behavior to Approach B (Better long term architecture)
   Approach B: Change to Restrict + manual link management (migration needed)
   1. Change OnDelete(DeleteBehavior.Cascade) → OnDelete(DeleteBehavior.Restrict)
   2. In delete endpoint: manually delete link rows whose ChromaDB deletion succeeded (or non-session_* links), leave the rest
   3. Delete the session → DB FK constraint blocks this because orphan links still reference it
   Problem with B: the DB FK constraint will prevent deleting the session while orphan links exist. We'd need to either drop the FK constraint entirely or add the IsOrphaned column with a nullable SessionId (which requires restructuring the composite PK).
 */

// Runs once at startup: finds SessionCollectionLink rows whose SessionId no longer exists
// in the Sessions table, deletes the corresponding ChromaDB collection via Librarian,
// then removes the orphaned link row.
public class OrphanCollectionCleanupWorker : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OrphanCollectionCleanupWorker> _logger;

    public OrphanCollectionCleanupWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<OrphanCollectionCleanupWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("OrphanCollectionCleanupWorker: scanning for orphaned collection links.");

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var librarianClient = scope.ServiceProvider.GetRequiredService<ILibrarianClient>();

        try
        {
            var allSessionIds = await db.Sessions.Select(s => s.Id).ToListAsync(cancellationToken);
            var sessionIdSet = new HashSet<Guid>(allSessionIds);

            var orphans = await db.SessionCollectionLinks
                .Where(l => !sessionIdSet.Contains(l.SessionId))
                .ToListAsync(cancellationToken);

            if (!orphans.Any())
            {
                _logger.LogInformation("OrphanCollectionCleanupWorker: no orphaned links found.");
                return;
            }

            _logger.LogInformation("OrphanCollectionCleanupWorker: found {Count} orphaned link(s).", orphans.Count);

            foreach (var orphan in orphans)
            {
                bool shouldRemoveLink = true;

                if (!string.IsNullOrWhiteSpace(orphan.CollectionName))
                {
                    if (orphan.CollectionName.StartsWith("session_", StringComparison.OrdinalIgnoreCase))
                    {
                        // Implicit session collection — safe to delete from ChromaDB.
                        try
                        {
                            await librarianClient.DeleteSessionCollectionAsync(orphan.CollectionName, cancellationToken);
                            _logger.LogInformation(
                                "OrphanCollectionCleanupWorker: deleted ChromaDB collection {CollectionName} for orphaned link.",
                                orphan.CollectionName);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex,
                                "OrphanCollectionCleanupWorker: failed to delete ChromaDB collection {CollectionName}. Leaving link for retry on next startup.",
                                orphan.CollectionName);
                            shouldRemoveLink = false;
                        }
                    }
                    else
                    {
                        // Manually-linked collection — never delete from ChromaDB, just clean up the stale link row.
                        _logger.LogDebug(
                            "OrphanCollectionCleanupWorker: skipping ChromaDB deletion for manually-linked collection {CollectionName}.",
                            orphan.CollectionName);
                    }
                }

                if (shouldRemoveLink)
                {
                    db.SessionCollectionLinks.Remove(orphan);
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("OrphanCollectionCleanupWorker: cleaned up {Count} orphaned link(s).", orphans.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "OrphanCollectionCleanupWorker: error during orphan cleanup.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
