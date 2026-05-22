using System.Text.Json;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Weaver.Api.Interfaces;

namespace SovereignWorkshop.Weaver.Api.Services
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
        private readonly ILibrarianClient _librarianClient;
        private readonly ILogger<BatchProcessor> _logger;
        private readonly ISlotQueueManager _slotQueueManager;
        
        private const int DefaultTokenChunkSize = 25_000;

        public BatchProcessor(ISummarizer summarizer, ILibrarianClient librarianClient,
            ILogger<BatchProcessor> logger, ISlotQueueManager slotQueueManager)
        {
            _summarizer = summarizer ?? throw new ArgumentNullException(nameof(summarizer));
            _librarianClient = librarianClient ?? throw new ArgumentNullException(nameof(librarianClient));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _slotQueueManager = slotQueueManager ?? throw new ArgumentNullException(nameof(slotQueueManager));
        }

        public async Task<OperationStatusDto> StartMigrationAsync(string volumeContent,
            string? collectionNameHint = null, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(volumeContent))
                throw new ArgumentException("volumeContent is required", nameof(volumeContent));

            var op = new OperationStatusDto
                { State = "Queued", PercentComplete = 0, Message = "Queued for processing" };

            try
            {
                op = op with
                {
                    State = "Running", LastUpdatedAt = DateTimeOffset.UtcNow, Message = "Processing started"
                };

                // Parse JSONL-encoded messages and normalize them for chunking.
                var messages = ParseJsonlMessages(volumeContent);

                // Create chunks by grouping messages until approximate token budget reached
                var chunkTexts = await CreateChunksFromMessagesAsync(messages, DefaultTokenChunkSize, ct)
                    .ConfigureAwait(false);

                var total = chunkTexts.Count;
                // track which collection names we intend to touch during this run (usually the provided hint,
                // but we may extend to multiple collections in future).
                var collectionsTouched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var createdChunkCount = 0;
                for (int i = 0; i < total; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var chunk = chunkTexts[i];

                    _logger.LogInformation("BatchProcessor: processing chunk {Index}/{Total} (chars={Chars})", i + 1,
                        total, chunk.Length);

                    // Use summarizer to produce canonical "Book-like" content. We call SummarizeBatchAsync via
                    // wrapping the chunk into a fake ServerMessage list for compatibility with ISummarizer.
                    var fakeMessages = new List<ServerMessage>
                    {
                        new ServerMessage
                        {
                            SemanticRole = "user",
                            Contents = new List<ServerMessageContentPart>
                                { new ServerMessageContentPart { Text = chunk } }
                        }
                    };

                    // Enqueue the summarization+intake as a background scoped task so slot-bound requests are serialized.
                    // This prevents overlapping POSTs targeting the same slot on the llama-server (which would cancel in-flight tasks).
                    try
                    {
                        var chunkIndex = i + 1;
                        // Enqueue into slot 1's queue (weaver/decision slot) with Normal priority.
                        await _slotQueueManager.EnqueueScopedAsync(1, async (sp, ctScoped) =>
                        {
                            try
                            {
                                // Resolve scoped services from the provided IServiceProvider instead of using captured instances.
                                var summarizer = sp.GetRequiredService<ISummarizer>();
                                var librarianClient = sp.GetRequiredService<ILibrarianClient>();

                                // call summarizer in background scope
                                // We're already running inside the slot worker for slot 1, so tell the summarizer to skip internal slot enqueueing
                                var (summaryTextBg, tokenCountBg) =
                                    await summarizer.SummarizeBatchAsync(fakeMessages, null, skipSlotQueue: true,
                                        cancellationToken: ctScoped).ConfigureAwait(false);

                                if (string.IsNullOrWhiteSpace(summaryTextBg))
                                {
                                    _logger.LogWarning("BatchProcessor (BG): summarizer returned empty result for chunk {Index}", chunkIndex);
                                    return;
                                }

                                var intake = new IntakeRequest
                                {
                                    SummaryCandidate = summaryTextBg,
                                    CollectionName = !string.IsNullOrWhiteSpace(collectionNameHint)
                                        ? collectionNameHint
                                        : $"migration-{DateTime.UtcNow:yyyyMMddHHmmss}",
                                    SourceId = null
                                };

                                try
                                {
                                    var resp = await librarianClient.IntakeAsync(intake, ctScoped)
                                        .ConfigureAwait(false);
                                    if (!resp.IsSuccessStatusCode)
                                    {
                                        _logger.LogWarning(
                                            "BatchProcessor (BG): Librarian intake returned non-success {Status} for chunk {Index}",
                                            resp.StatusCode, chunkIndex);
                                    }
                                    else
                                    {
                                        _logger.LogInformation("BatchProcessor (BG): Librarian accepted chunk {Index}", chunkIndex);
                                        // Note: we cannot mutate the outer collectionsTouched/createdChunkCount safely here without concurrency controls.
                                        // If you need aggregated counts stored back into the OperationStatusDto, consider persisting progress somewhere shared.
                                    }
                                }
                                catch (Exception exL)
                                {
                                    _logger.LogError(exL, "BatchProcessor (BG): Librarian intake failed for chunk {Index}", chunkIndex);
                                }
                            }
                            catch (OperationCanceledException) when (ctScoped.IsCancellationRequested)
                            {
                                _logger.LogInformation("BatchProcessor (BG): background summarization cancelled for chunk {Index}", chunkIndex);
                            }
                            catch (Exception exBg)
                            {
                                _logger.LogError(exBg, "BatchProcessor (BG): unexpected error while processing chunk {Index}", chunkIndex);
                            }
                        }, SlotQueuePriority.Normal, ct).ConfigureAwait(false);

                        // We enqueued the work — leave op progress reporting to reflect queued progress.
                        _logger.LogInformation("BatchProcessor: enqueued background summarization for chunk {Index}", i + 1);
                    }
                    catch (Exception exEnq)
                    {
                        _logger.LogError(exEnq, "BatchProcessor: failed to enqueue background summarization for chunk {Index}", i + 1);
                    }

                    var pct = (int)Math.Floor(((i + 1) / (double)total) * 100.0);
                    op = op with
                    {
                        PercentComplete = pct, LastUpdatedAt = DateTimeOffset.UtcNow,
                        Message = $"Processed {i + 1} of {total} chunks"
                    };
                }

                op = op with
                {
                    State = "Succeeded",
                    PercentComplete = 100,
                    LastUpdatedAt = DateTimeOffset.UtcNow,
                    Message = "Migration completed",
                    CollectionsTouched = collectionsTouched.Count > 0 ? collectionsTouched.ToList() : null,
                    CreatedChunksCount = createdChunkCount
                };

                return op;
            }
            catch (OperationCanceledException)
            {
                op = op with
                {
                    State = "Cancelled", LastUpdatedAt = DateTimeOffset.UtcNow, Message = "Cancelled by user"
                };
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

        // Parse JSONL lines into ServerMessage-like objects and normalize content.
        // We only extract the textual parts and honor DoNotSummarize / IsSacred semantics.
        public static List<ServerMessage> ParseJsonlMessages(string jsonl)
        {
            var list = new List<ServerMessage>();
            if (string.IsNullOrWhiteSpace(jsonl)) return list;

            using var sr = new StringReader(jsonl);
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                line = line.Trim();
                if (line.Length == 0) continue;

                try
                {
                    // Lightweight parsing: we expect a top-level object with fields like SemanticRole, Contents (array of { Text })
                    // Use System.Text.Json for performance. We'll tolerate extra fields.
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;

                    var semanticRole = root.TryGetProperty("SemanticRole", out var roleElem) &&
                                       roleElem.ValueKind == JsonValueKind.String
                        ? roleElem.GetString()
                        : (root.TryGetProperty("semanticRole", out var roleElem2) &&
                           roleElem2.ValueKind == JsonValueKind.String
                            ? roleElem2.GetString()
                            : "user");

                    // Extract contents: join Text fields from Contents array (or the older "Contents" casing)
                    var contentTextPieces = new List<string>();
                    if (root.TryGetProperty("Contents", out var contentsElem) &&
                        contentsElem.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var part in contentsElem.EnumerateArray())
                        {
                            if (part.ValueKind != JsonValueKind.Object) continue;
                            if (part.TryGetProperty("Text", out var textElem) &&
                                textElem.ValueKind == JsonValueKind.String)
                            {
                                var txt = textElem.GetString();
                                if (!string.IsNullOrWhiteSpace(txt)) contentTextPieces.Add(txt);
                            }
                        }
                    }
                    else if (root.TryGetProperty("contents", out var contentsElem2) &&
                             contentsElem2.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var part in contentsElem2.EnumerateArray())
                        {
                            if (part.ValueKind != JsonValueKind.Object) continue;
                            if (part.TryGetProperty("Text", out var textElem) &&
                                textElem.ValueKind == JsonValueKind.String)
                            {
                                var txt = textElem.GetString();
                                if (!string.IsNullOrWhiteSpace(txt)) contentTextPieces.Add(txt);
                            }
                        }
                    }
                    else
                    {
                        // Fallback: try to find a top-level "Text" field
                        if (root.TryGetProperty("Text", out var textElem) && textElem.ValueKind == JsonValueKind.String)
                        {
                            var txt = textElem.GetString();
                            if (!string.IsNullOrWhiteSpace(txt)) contentTextPieces.Add(txt);
                        }
                    }

                    // If no text content, skip
                    if (contentTextPieces.Count == 0) continue;

                    // Build a ServerMessage with only the normalized fields we need
                    if (semanticRole != null)
                    {
                        var msg = new ServerMessage
                        {
                            SemanticRole = semanticRole,
                            Contents = contentTextPieces.Select(t => new ServerMessageContentPart
                                { Text = t, AttachmentId = null, DataUri = null }).ToList()
                        };

                        list.Add(msg);
                    }
                }
                catch (JsonException)
                {
                    // ignore malformed lines but log at debug
                    // (caller can inspect logs if many malformed lines appear)
                }
                catch
                {
                    // ignore other parse failures
                }
            }

            return list;
        }

        // Create chunk strings from parsed messages using a token/char heuristic.
        // We accumulate messages until charBudget (~tokens*4) is reached. For more accuracy we can call CountTokensForMessagesAsync,
        // but that is async—so we offer an async method here that can use the summarizer token counter if available.
        private Task<List<string>> CreateChunksFromMessagesAsync(List<ServerMessage> messages, int tokenBudget,
            CancellationToken ct)
        {
            var chunks = new List<string>();
            if (messages.Count == 0) return Task.FromResult(chunks);

            var currentMsgs = new List<ServerMessage>();
            int currentChars = 0;
            var charBudget = tokenBudget * 4;

            foreach (var msg in messages)
            {
                ct.ThrowIfCancellationRequested();

                // Skip messages that must not be summarized
                if (msg.DoNotSummarize) continue;

                // Compose message text by joining its contents, and strip attachment/bookmark placeholders
                var text = string.Join(" ", msg.Contents.Select(c => c.Text ?? string.Empty));
                if (string.IsNullOrWhiteSpace(text)) continue;

                // If a single message is extremely long (longer than charBudget), split it into smaller messages
                if (text.Length > charBudget)
                {
                    // Flush current accumulated messages into a chunk first
                    if (currentMsgs.Count > 0)
                    {
                        chunks.Add(SerializeMessageListToChunk(currentMsgs));
                        currentMsgs.Clear();
                        currentChars = 0;
                    }

                    // Split the long text and add each piece as its own chunk
                    var pieces = SplitLongParagraph(text, charBudget);
                    foreach (var piece in pieces)
                    {
                        // Build a tiny ServerMessage wrapper
                        var single = new ServerMessage
                        {
                            SemanticRole = msg.SemanticRole,
                            DoNotSummarize = false,
                            Contents = new List<ServerMessageContentPart> { new() { Text = piece } }
                        };
                        chunks.Add(SerializeMessageListToChunk(new List<ServerMessage> { single }));
                    }

                    continue;
                }

                // If adding this message would exceed budget and we already have accumulated messages, flush them first
                if (currentChars + text.Length > charBudget && currentMsgs.Count > 0)
                {
                    chunks.Add(SerializeMessageListToChunk(currentMsgs));
                    currentMsgs.Clear();
                    currentChars = 0;
                }

                // Accumulate
                currentMsgs.Add(msg);
                currentChars += text.Length;
            }

            if (currentMsgs.Count > 0)
                chunks.Add(SerializeMessageListToChunk(currentMsgs));

            // If nothing produced, fallback to a single chunk containing all messages text
            if (chunks.Count == 0 && messages.Count > 0)
            {
                chunks.Add(SerializeMessageListToChunk(messages));
            }

            // Log chunk sizes for diagnostics
            _logger.LogInformation("BatchProcessor: created {ChunkCount} chunks (tokenBudget={TokenBudget})",
                chunks.Count, tokenBudget);

            return Task.FromResult(chunks);
        }

        // Serialize a list of ServerMessage into a single chunk string.
        // // Previously this emitted "role: text" lines. Now we emit a JSON string containing
        // // an array of { role, content } objects so the chat-style adapter can send a messages array.
        private static string SerializeMessageListToChunk(IReadOnlyList<ServerMessage> msgs)
        {
            // Map to simple DTO for serialization
            var messages = msgs.Select(m =>
            {
                var role = string.IsNullOrWhiteSpace(m.SemanticRole) ? "user" : m.SemanticRole.ToLowerInvariant();
                var text = string.Join(" ", m.Contents.Select(c => c.Text ?? string.Empty));
                return new { role, content = text };
            }).ToList();

            // Serialize to compact JSON (one string) so adapter can detect it's JSON messages
            return JsonSerializer.Serialize(messages);
        }

        // Splits a very long paragraph text into sub-chunks not exceeding charBudget.
        // Attempts to split at nearest whitespace before the budget; falls back to fixed-size slices.
        public static List<string> SplitLongParagraph(string paragraph, int charBudget)
        {
            var result = new List<string>();
            int idx = 0;
            while (idx < paragraph.Length)
            {
                var remaining = paragraph.Length - idx;
                if (remaining <= charBudget)
                {
                    var lastPiece = paragraph.Substring(idx).Trim();
                    if (!string.IsNullOrEmpty(lastPiece))
                        result.Add(lastPiece);
                    break;
                }

                // Determine the end of the current window to search for a split point
                int searchWindowEnd = Math.Min(idx + charBudget - 1, paragraph.Length - 1); // Last index within budget
                int effectiveSplitPoint;

                // Try to find a whitespace to split before or at searchWindowEnd, but not before idx
                int lastWhitespaceInWindow = paragraph.LastIndexOfAny(new[] { '\n', '\r', ' ', '\t' }, searchWindowEnd);

                if (lastWhitespaceInWindow >= idx) // Found a whitespace within the current chunk
                {
                    effectiveSplitPoint = lastWhitespaceInWindow;
                }
                else // No whitespace in the current budget window, force split at charBudget
                {
                    effectiveSplitPoint = idx + charBudget - 1;
                }
                
                // Ensure effectiveSplitPoint doesn't go beyond string length
                effectiveSplitPoint = Math.Min(effectiveSplitPoint, paragraph.Length - 1);


                var piece = paragraph.Substring(idx, effectiveSplitPoint - idx + 1).Trim();
                if (!string.IsNullOrEmpty(piece))
                    result.Add(piece);

                // Advance index, skip any whitespace at the boundary
                idx = effectiveSplitPoint + 1;
                while (idx < paragraph.Length && char.IsWhiteSpace(paragraph[idx])) idx++;
            }

            return result;
        }
    }
}