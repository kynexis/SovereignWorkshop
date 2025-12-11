using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Utils;

namespace SovereignWorkshop.Librarian.Services
{
    // Hosted worker that drains the decision queue and calls the ILibrarianDecisionService.
    // Keeps a simple concurrency and pacing policy to avoid overloading the local LLM.
    public class DecisionBackgroundWorker : BackgroundService
    {
        private readonly IDecisionQueue _queue;
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<DecisionBackgroundWorker> _logger;
        private readonly int _delayBetweenCallsMs;

        public DecisionBackgroundWorker(IDecisionQueue queue, IServiceProvider serviceProvider,
            ILogger<DecisionBackgroundWorker> logger, IConfiguration configuration)
        {
            _queue = queue ?? throw new ArgumentNullException(nameof(queue));
            _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            // Configurable throttle (ms) between model calls; default 500ms
            _delayBetweenCallsMs = configuration.GetValue<int?>("Librarian:DecisionCallDelayMs") ?? 500;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("DecisionBackgroundWorker starting. DelayBetweenCallsMs={Delay}", _delayBetweenCallsMs);

            await foreach (var req in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    _logger.LogInformation("DecisionBackgroundWorker: processing decision for RevelationItem {Id}", req.RevelationItemId);

                    // Resolve a scoped ILibrarianDecisionService for this request so scoped dependencies (DbContext, repo) are correct.
                    using var scope = _serviceProvider.CreateScope();
                    var decisionService = scope.ServiceProvider.GetRequiredService<ILibrarianDecisionService>();

                    // --- DUPLICATE GUARD: check whether a decision already exists for this revelation/chunk ---
                    try
                    {
                        var repo = scope.ServiceProvider.GetRequiredService<LibrarianRepository>();
                        // If DecisionRequest provided an ArchivalDecisionId, assume Layer1 already created the pending row;
                        // we will not skip processing (Decision worker will update that row). Otherwise check by revelation.
                        if (req.ArchivalDecisionId.HasValue)
                        {
                            // Optional: load the decision row to ensure it exists; log if missing but continue
                            var adDto = await repo.GetArchivalDecisionDtoAsync(req.ArchivalDecisionId.Value, stoppingToken).ConfigureAwait(false);
                            if (adDto != null)
                            {
                                _logger.LogInformation("DecisionBackgroundWorker: processing existing ArchivalDecision {AdId} for RevelationItem {Id}", req.ArchivalDecisionId.Value, req.RevelationItemId);
                            }
                        }
                        else
                        {
                            var rev = await repo.GetRevelationItemAsync(req.RevelationItemId, stoppingToken)
                                .ConfigureAwait(false);
                            if (rev != null && rev.Decisions != null && rev.Decisions.Count > 0)
                            {
                                // Only skip processing if there is at least one FINAL decision present.
                                // Treat "Pending" (Layer1 escalation) as non-final and allow processing.
                                bool hasFinalDecision = rev.Decisions.Any(d =>
                                    LibrarianGeneralHelpers.IsFinalDecision(d.Decision));

                                if (hasFinalDecision)
                                {
                                    _logger.LogInformation(
                                        "DecisionBackgroundWorker: skipping EvaluateAsync for {Id} because a final ArchivalDecision already exists",
                                        req.RevelationItemId);
                                    continue;
                                }

                                _logger.LogDebug(
                                    "DecisionBackgroundWorker: found only pending/ephemeral ArchivalDecision(s) for {Id}; proceeding to EvaluateAsync",
                                    req.RevelationItemId);
                            }
                        }
                    }
                    catch (Exception checkEx)
                    {
                        // If the check fails, log and proceed — fail-open so we don't lose processing.
                        _logger.LogDebug(checkEx,
                            "DecisionBackgroundWorker: failed to check existing decisions for {Id}; proceeding to EvaluateAsync",
                            req.RevelationItemId);
                    }
                    // --- end duplicate guard ---

                    // Call the DecisionService (this persists an ArchivalDecision row)
                    // Note: DecisionRequests no longer include a preferred chunk id; pass null for chunk parameter.
                    // Pass through ArchivalDecisionId when available so the DecisionService can update the same DB row.
                    var result = await decisionService
                        .EvaluateAsync(req.RevelationItemId, req.ContextText, req.ArchivalDecisionId, stoppingToken)
                        .ConfigureAwait(false);

                    _logger.LogInformation("DecisionBackgroundWorker: decision for {Id} => {Action}",
                        req.RevelationItemId, result.Action);

                    // If the decision is one that indicates we should make the chunk searchable, perform the vector upsert now.
                    // Accept/Merge will all trigger the same upsert behavior for now.
                    // TODO: Refine Merge logic to not be identical to Accept.
                    if (result.Action == DecisionAction.Accept ||
                        result.Action == DecisionAction.Merge )
                    {
                        try
                        {
                            // Resolve vector store and repository to determine collectionName
                            var repo = scope.ServiceProvider.GetRequiredService<LibrarianRepository>();
                            var vectorStore = scope.ServiceProvider.GetRequiredService<IVectorStore>();

                            var chunks = await repo.GetChunksForRevelationAsync(req.RevelationItemId, stoppingToken)
                                .ConfigureAwait(false);
                            var collectionName = chunks?.FirstOrDefault()?.CollectionName ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(collectionName))
                            {
                                _logger.LogWarning(
                                    "DecisionBackgroundWorker: could not determine collectionName for RevelationItem {Id}; attempting to use default.",
                                    req.RevelationItemId);
                                collectionName =
                                    scope.ServiceProvider.GetRequiredService<IConfiguration>()
                                        .GetValue<string>("Librarian:DefaultCollectionName") ?? "Genesis-Memory-Core";
                            }

                            _logger.LogInformation(
                                "DecisionBackgroundWorker: invoking vector-store upsert for RevelationItem {Id} into collection {Collection}",
                                req.RevelationItemId, collectionName);
                            await vectorStore
                                .UpsertEmbeddingsForRevelationAsync(req.RevelationItemId, collectionName, stoppingToken)
                                .ConfigureAwait(false);
                            _logger.LogInformation(
                                "DecisionBackgroundWorker: vector upsert requested for RevelationItem {Id}",
                                req.RevelationItemId);
                        }
                        catch (Exception exUpsert)
                        {
                            _logger.LogError(exUpsert,
                                "DecisionBackgroundWorker: failed to upsert chunks for RevelationItem {Id} after decision {Action}",
                                req.RevelationItemId, result.Action);
                        }
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    _logger.LogInformation("DecisionBackgroundWorker: cancellation requested while processing.");
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "DecisionBackgroundWorker: failed processing decision for item.");
                    // swallow and continue to next to avoid worker crash
                }

                // Simple pacing to avoid saturating the local model
                try
                {
                    await Task.Delay(_delayBetweenCallsMs, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }

            _logger.LogInformation("DecisionBackgroundWorker stopping (queue drained or cancellation requested).");
        }
    }
}