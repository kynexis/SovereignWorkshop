using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Core.Models.Librarian;

namespace SovereignWorkshop.Weaver
{
    /// <summary>
    /// Simple sequential BatchProcessor for migration volumes.
    /// Splits volume into approximate token batches using a chars/4 heuristic and paragraph boundaries,
    /// invokes the local summarizer/weaver logic and then posts intake requests to the Librarian via ILibrarianClient.
    /// Designed to be conservative and single-threaded by default.
    /// </summary>
    public class BatchProcessor : IBatchProcessor
    {
        private readonly ISummarizer _summarizer;
        private readonly ILLMClient _llmClient;
        private readonly ILibrarianClient _librarianClient;
        private readonly ILogger<BatchProcessor> _logger;

        // tuneable per-instance or via configuration (25k tokens default -> chars heuristic)
        private const int DefaultTokenChunkSize = 25_000;

        public BatchProcessor(ISummarizer summarizer, ILLMClient llmClient, ILibrarianClient librarianClient, ILogger<BatchProcessor> logger)
        {
            _summarizer = summarizer ?? throw new ArgumentNullException(nameof(summarizer));
            _llmClient = llmClient ?? throw new ArgumentNullException(nameof(llmClient));
            _librarianClient = librarianClient ?? throw new ArgumentNullException(nameof(librarianClient));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<OperationStatusDto> StartMigrationAsync(string volumeContent, string? collectionNameHint = null, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(volumeContent))
                throw new ArgumentException("volumeContent is required", nameof(volumeContent));

            var op = new OperationStatusDto { State = "Queued", PercentComplete = 0, Message = "Queued for processing" };

            try
            {
                op = op with { State = "Running", LastUpdatedAt = DateTimeOffset.UtcNow, Message = "Processing started" };

                // Split the volume into paragraph blocks first
                var paragraphs = SplitIntoParagraphs(volumeContent);

                // Create chunks by grouping paragraphs until approximate token budget reached
                var chunkTexts = CreateChunksByTokenHeuristic(paragraphs, DefaultTokenChunkSize);

                int total = chunkTexts.Count;
                for (int i = 0; i < total; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var chunk = chunkTexts[i];

                    _logger.LogInformation("BatchProcessor: processing chunk {Index}/{Total} (chars={Chars})", i + 1, total, chunk.Length);

                    // Use summarizer to produce canonical "Book-like" content. We call SummarizeBatchAsync via
                    // wrapping the chunk into a fake ServerMessage list for compatibility with ISummarizer.
                    var fakeMessages = new List<ServerMessage>
                    {
                        new ServerMessage
                        {
                            SemanticRole = "user",
                            Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { Text = chunk } }
                        }
                    };

                    var (summaryText, tokenCount) = await _summarizer.SummarizeBatchAsync(fakeMessages, null, ct).ConfigureAwait(false);

                    if (string.IsNullOrWhiteSpace(summaryText))
                    {
                        _logger.LogWarning("BatchProcessor: summarizer returned empty result for chunk {Index}", i + 1);
                    }
                    else
                    {
                        // Build intake request and POST to Librarian (fire-and-wait to ensure ingestion queued)
                        var intake = new IntakeRequest
                        {
                            SummaryCandidate = summaryText,
                            CollectionName = !string.IsNullOrWhiteSpace(collectionNameHint) ? collectionNameHint : $"migration-{DateTime.UtcNow:yyyyMMddHHmmss}",
                            SourceId = null
                        };

                        try
                        {
                            var resp = await _librarianClient.IntakeAsync(intake, ct).ConfigureAwait(false);
                            if (!resp.IsSuccessStatusCode)
                            {
                                _logger.LogWarning("BatchProcessor: Librarian intake returned non-success {Status} for chunk {Index}", resp.StatusCode, i + 1);
                            }
                            else
                            {
                                _logger.LogInformation("BatchProcessor: Librarian accepted chunk {Index}", i + 1);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "BatchProcessor: Librarian intake failed for chunk {Index}", i + 1);
                            // proceed (we don't fail the whole batch immediately; mark progress)
                        }
                    }

                    var pct = (int)Math.Floor(((i + 1) / (double)total) * 100.0);
                    op = op with { PercentComplete = pct, LastUpdatedAt = DateTimeOffset.UtcNow, Message = $"Processed {i + 1} of {total} chunks" };
                }

                op = op with { State = "Succeeded", PercentComplete = 100, LastUpdatedAt = DateTimeOffset.UtcNow, Message = "Migration completed" };
                return op;
            }
            catch (OperationCanceledException)
            {
                op = op with { State = "Cancelled", LastUpdatedAt = DateTimeOffset.UtcNow, Message = "Cancelled by user" };
                _logger.LogInformation("BatchProcessor: operation cancelled.");
                return op;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "BatchProcessor: migration failed.");
                op = op with { State = "Failed", LastUpdatedAt = DateTimeOffset.UtcNow, Message = ex.Message };
                return op;
            }
        }

        private static List<string> SplitIntoParagraphs(string text)
        {
            // Normalize newlines and split on double-newline sequences. Keep trimming.
            var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
            var paras = normalized.Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .ToList();
            return paras;
        }

        private static List<string> CreateChunksByTokenHeuristic(List<string> paragraphs, int tokenBudget)
        {
            // Approx tokens ~ chars / 4. Use conservative grouping by accumulating paragraphs until chars budget reached.
            var chunks = new List<string>();
            var current = new List<string>();
            var currentChars = 0;
            var charBudget = tokenBudget * 4;

            foreach (var p in paragraphs)
            {
                var pLen = p.Length;
                if (currentChars + pLen > charBudget && current.Count > 0)
                {
                    chunks.Add(string.Join("\n\n", current));
                    current.Clear();
                    currentChars = 0;
                }

                current.Add(p);
                currentChars += pLen;
            }

            if (current.Count > 0)
                chunks.Add(string.Join("\n\n", current));

            // ensure at least one chunk
            if (chunks.Count == 0 && paragraphs.Count > 0)
                chunks.Add(string.Join("\n\n", paragraphs));

            return chunks;
        }
    }

    public interface IBatchProcessor
    {
        Task<OperationStatusDto> StartMigrationAsync(string volumeContent, string? collectionNameHint = null, CancellationToken ct = default);
    }
}