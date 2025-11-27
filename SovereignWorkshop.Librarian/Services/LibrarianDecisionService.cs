using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;

namespace SovereignWorkshop.Librarian.Services
{
    /// <summary>
    /// Simple Librarian Decision Service that calls the configured LLamaServer librarian model
    /// and persists an ArchivalDecision row. Designed for asynchronous invocation from the background pipeline.
    /// </summary>
    public class LibrarianDecisionService : ILibrarianDecisionService
    {
        private readonly IHttpClientFactory _httpFactory;
        private readonly IConfiguration _cfg;
        private readonly ILogger<LibrarianDecisionService> _logger;
        private readonly LibrarianRepository _repo;
        private readonly LibrarianDbContext _db;
        private readonly IEmbeddingProvider _embeddingProvider;
        private readonly ChromaClient _chroma;
        private readonly IVectorStore _vectorStore;
        private readonly IHostEnvironment _env;
        private readonly string? _librarianGrammarPath;
        private string? _cachedGrammarText;

        // Diagnostic counter for how many times EvaluateAsync aborted due to missing collection/chunk context.
        // Use Interlocked to update so it's safe across threads.
        private static long _decisionAbortMissingCollectionCount = 0;

        public LibrarianDecisionService(IHttpClientFactory httpFactory, IConfiguration cfg,
            ILogger<LibrarianDecisionService> logger, LibrarianRepository repo, LibrarianDbContext db,
            IEmbeddingProvider embeddingProvider, ChromaClient chroma, IVectorStore vectorStore, IHostEnvironment env)
        {
            _httpFactory = httpFactory;
            _cfg = cfg;
            _logger = logger;
            _repo = repo;
            _db = db;
            _embeddingProvider = embeddingProvider ?? throw new ArgumentNullException(nameof(embeddingProvider));
            _chroma = chroma ?? throw new ArgumentNullException(nameof(chroma));
            _vectorStore = vectorStore ?? throw new ArgumentNullException(nameof(vectorStore));
            _env = env ?? throw new ArgumentNullException(nameof(env));
            _librarianGrammarPath = _cfg.GetValue<string?>("Librarian:GrammarPath");
        }

        public async Task<DecisionResult> EvaluateAsync(Guid revelationItemId, string contextText,
            Guid? chunkId = null,
            CancellationToken cancellationToken = default)
        {
            var result = new DecisionResult
            {
                Action = DecisionAction.NeedsHumanReview,
                Reasoning = "No decision (default)."
            };

            // Load model name from config: prefer "LLamaServer:Archivist:LibrarianModel", fallback to "LLamaServer:Archivist:LibrarianModel"
            var model = _cfg["LLamaServer:Archivist:LibrarianModel"] ?? _cfg["LLamaServer:LibrarianModel"];
            if (string.IsNullOrWhiteSpace(model))
            {
                _logger.LogWarning(
                    "LibrarianDecisionService: No LibrarianModel configured; defaulting to NeedsHumanReview.");
                result.Reasoning = "No LibrarianModel configured.";
                return result;
            }

            var client = _httpFactory.CreateClient("LLamaServer.Archivist");

            // Resolve the canonical item and (optionally) gather nearby context from Chroma to inject into the prompt.
            string canonical = contextText ?? string.Empty;
            string collectionName = _cfg.GetValue<string>("Librarian:DefaultCollectionName") ?? "DefaultCollection";
            try
            {
                var rev = await _repo.GetRevelationItemAsync(revelationItemId, cancellationToken).ConfigureAwait(false);
                if (rev != null)
                {
                    if (string.IsNullOrWhiteSpace(canonical) && !string.IsNullOrWhiteSpace(rev.CanonicalText))
                    {
                        canonical = rev.CanonicalText;
                    }
                    // Prefer collection name stored on chunks belonging to this revelation.
                    // If caller provided a chunkId we'll prefer that chunk (handled below), otherwise read first chunk for the revelation.
                    try
                    {
                        var chunksForRev = await _repo.GetChunksForRevelationAsync(rev.Id, cancellationToken).ConfigureAwait(false);
                        var firstChunk = chunksForRev?.FirstOrDefault();
                        if (firstChunk != null && !string.IsNullOrWhiteSpace(firstChunk.CollectionName))
                        {
                            collectionName = firstChunk.CollectionName;
                        }
                    }
                    catch (Exception exInner)
                    {
                        _logger.LogDebug(exInner, "LibrarianDecisionService: failed to read chunks for RevelationItem {Id}", rev.Id);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "LibrarianDecisionService: could not load RevelationItem {Id} for contextual neighbors.", revelationItemId);
            }

            // CRITICAL: require a valid collectionName coming from chunk metadata.
            // If we cannot determine the Chroma collection (from chunk metadata), abort — the Librarian cannot safely make decisions without real neighbor data.
            if (string.IsNullOrWhiteSpace(collectionName))
            {
                var msg =
                    $"LibrarianDecisionService: cannot determine Chroma collection for RevelationItem {revelationItemId}; aborting decision (needs human review).";
                _logger.LogError(msg);
                
                // Increment diagnostic counter so we can observe how often this happens.
                Interlocked.Increment(ref _decisionAbortMissingCollectionCount);
                
                // Return conservative result without calling the LLM or persisting an ArchivalDecision row.
                return new DecisionResult
                {
                    Action = DecisionAction.NeedsHumanReview,
                    Reasoning = "Missing chunk/collection context; cannot perform automated decision safely."
                };
            }

            // Build a richer context using canonical + top neighbors from Chroma (if available).
            var neighborsBuilder = new StringBuilder();
            neighborsBuilder.AppendLine("Nearby existing contexts (from vector DB):");
            
            // If a specific chunkId was provided, prefer its collectionName and text for neighbor lookup/context
            if (chunkId.HasValue)
            {
                try
                {
                    var chunk = await _repo.GetChunkAsync(chunkId.Value, cancellationToken).ConfigureAwait(false);
                    if (chunk != null)
                    {
                        if (!string.IsNullOrWhiteSpace(chunk.CollectionName))
                            collectionName = chunk.CollectionName;
                        // Use chunk text as the most-relevant canonical snippet for neighbor-query/prompt
                        if (!string.IsNullOrWhiteSpace(chunk.Text))
                            canonical = chunk.Text;
                    }
                }
                catch (Exception exChunk)
                {
                    _logger.LogDebug(exChunk, "LibrarianDecisionService: failed to load chunk {ChunkId}", chunkId);
                }
            }

            try
            {
                // Create an embedding for the canonical text and query Chroma for neighbors.
                var emb = await _embeddingProvider
                    .GenerateEmbeddingsAsync(new[] { canonical ?? string.Empty }, EmbeddingType.Query,
                        cancellationToken).ConfigureAwait(false);
                var qvec = emb?.FirstOrDefault().ToArray() ?? Array.Empty<float>();
                if (qvec.Length > 0)
                {
                    // Resolve collection via Chroma client (GetOrCreate returns ChromaCollection with Id)
                    var chromaColl = await _chroma.GetOrCreateCollectionAsync(collectionName, cancellationToken)
                        .ConfigureAwait(false);
                    var chromaCollectionId = chromaColl?.Id;
                    if (!string.IsNullOrWhiteSpace(chromaCollectionId))
                    {
                        // use same IntakeTopK as configured
                        var topK = _cfg.GetValue<int?>("Librarian:IntakeTopK") ?? 10;
                        var qres = await _chroma
                            .QueryEmbeddingsAsync(chromaCollectionId, qvec, topK, null, cancellationToken)
                            .ConfigureAwait(false);
                        if (qres?.Metadatas != null && qres.Metadatas.Count > 0 && qres.Metadatas[0].Count > 0)
                        {
                            int n = 0;
                            foreach (var md in qres.Metadatas[0])
                            {
                                if (n++ >= topK) break;
                                if (md is IDictionary<string, object> dict && dict.TryGetValue("text", out var t) &&
                                    t != null)
                                {
                                    neighborsBuilder.AppendLine($"- Neighbor[{n}]: {t.ToString()?.Trim()}");
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "LibrarianDecisionService: failed to fetch neighbor context from Chroma for {Collection}", collectionName);
            }

            var neighborsText = neighborsBuilder.ToString();

            // Build a compact prompt using canonical + neighbors (separate slots).
            var prompt = BuildPrompt(canonical ?? string.Empty, neighborsText);

            var requestPayload = new
            {
                model = model,
                prompt = prompt,
                // Force synchronous single response (no streaming) for easier parsing and storage.
                stream = false,
                // Keep the call short: we only need reasoning + structured decision
                max_tokens = 512,
                temperature = 0.2,
                grammar = _cachedGrammarText,
                slot_id = 0,
                cache_prompt = false
            };

            var json = JsonSerializer.Serialize(requestPayload);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");

            // Call the LLamaServer HTTP endpoint path for generation (assumes /api/generate or similar for your LLamaServer setup).
            // If your local LLamaServer endpoint expects a different route, adjust here.
            var resp = await client.PostAsync("/api/generate", content, cancellationToken).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogWarning("LibrarianDecisionService: LLamaServer returned {Status}: {Body}", resp.StatusCode, err);
                result.Reasoning = "Model call failed: " + resp.StatusCode;
                result.RawModelResponse = err;
            }
            else
            {
                var respBody = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                result.RawModelResponse = respBody;

                try
                {
                    // Try to parse structured JSON from the final model output (the model may stream multiple JSON fragments).
                    var parsed = TryParseFinalJsonObject(respBody);
                    if (parsed.found)
                    {
                        // if model returned a structured object: map fields
                        result.Action = MapToAction(parsed.decision ?? string.Empty);
                        result.Reasoning = (parsed.reasoning ?? string.Empty).Trim();
                    }
                    else
                    {
                        // fallback: line-based heuristics
                        var fallback = ParseModelResponseFallback(respBody);
                        result.Action = fallback.action;
                        result.Reasoning = fallback.reasoning;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    _logger.LogInformation("LibrarianDecisionService: evaluation canceled for {Id}", revelationItemId);
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "LibrarianDecisionService: EvaluateAsync failed for {Id}", revelationItemId);
                    result.Action = DecisionAction.NeedsHumanReview;
                    result.Reasoning = "Exception during decision: " + ex.Message;
                }
            }

            // Persist an ArchivalDecision row for traceability (create new row).
            try
            {
                var decision = new ArchivalDecision
                {
                    Id = Guid.NewGuid(),
                    ChunkId = chunkId, // optionally set if caller provided a chunk id
                    RevelationItemId = revelationItemId,
                    Decision = result.Action.ToString(),        // map to ArchivalDecision.Decision
                    Reason = string.IsNullOrWhiteSpace(result.Reasoning) ? "No concise reasoning produced." : result.Reasoning,
                    DetailsJson = result.RawModelResponse,      // store raw model output (full)
                    CreatedUtc = DateTime.UtcNow,
                    ReviewedBy = null
                };

                _db.ArchivalDecisions.Add(decision);
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "LibrarianDecisionService: Failed to persist ArchivalDecision for {Id}", revelationItemId);
            }

            // If decision indicates we should make the revelation searchable, delegate embedding/upsert to repository
            if (result.Action == DecisionAction.Accept ||
                result.Action == DecisionAction.Merge ||
                result.Action == DecisionAction.Append)
            {
                try
                {
                    await _vectorStore
                        .UpsertEmbeddingsForRevelationAsync(revelationItemId, collectionName, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception exUp)
                {
                    _logger.LogError(exUp,
                        "LibrarianDecisionService: failed to upsert embeddings for RevelationItem {Id} after decision {Action}",
                        revelationItemId, result.Action);
                }
            }
            return result;
        }

        // Try to find and parse the last complete JSON object from model output.
        // Returns (found, decision, reasoning, rawJson)
        private static (bool found, string? decision, string? reasoning, string? raw) TryParseFinalJsonObject(
            string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return (false, null, null, null);

            // Look for JSON objects in the raw string. We pick the last {...} as the most complete.
            try
            {
                var matches = System.Text.RegularExpressions.Regex.Matches(raw, @"\{(?:[^{}]|(?<open>\{)|(?<-open>\}))*\}(?(open)(?!))",
                    System.Text.RegularExpressions.RegexOptions.Singleline);
                if (matches.Count > 0)
                {
                    var last = matches[matches.Count - 1].Value;
                    using var doc = JsonDocument.Parse(last);
                    string? dec = null;
                    string? reason = null;
                    if (doc.RootElement.TryGetProperty("decision", out var d)) dec = d.GetString();
                    if (doc.RootElement.TryGetProperty("reasoning", out var r)) reason = r.GetString();
                    // Additional common keys we support
                    if (dec == null && doc.RootElement.TryGetProperty("decision_type", out var d2)) dec = d2.GetString();
                    if (reason == null && doc.RootElement.TryGetProperty("reason", out var r2)) reason = r2.GetString();

                    return (true, dec, reason, last);
                }
            }
            catch
            {
                // ignore parse errors here — fallback will handle
            }

            return (false, null, null, null);
        }

        // Fallback parser: look for DECISION: and REASON: lines or try to extract a short summary.
        private static (DecisionAction action, string reasoning) ParseModelResponseFallback(string resp)
        {
            if (string.IsNullOrWhiteSpace(resp)) return (DecisionAction.NeedsHumanReview, "Empty model response");

            // Try to find DECISION: and REASON: tokens in lines
            string foundDecision = string.Empty;
            string foundReason = string.Empty;
            var lines = resp.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                var l = line.Trim();
                if (l.StartsWith("DECISION:", StringComparison.OrdinalIgnoreCase))
                {
                    foundDecision = l.Substring("DECISION:".Length).Trim();
                }
                else if (l.StartsWith("REASON:", StringComparison.OrdinalIgnoreCase))
                {
                    foundReason = l.Substring("REASON:".Length).Trim();
                }
            }

            if (!string.IsNullOrWhiteSpace(foundDecision))
            {
                return (MapToAction(foundDecision), string.IsNullOrWhiteSpace(foundReason) ? TruncateForReason(resp) : foundReason);
            }

            // As a last resort, create a short one-line reason using the first non-empty line (trimmed).
            var firstNonEmpty = lines.Length > 0 ? lines[0].Trim() : string.Empty;
            return (DecisionAction.NeedsHumanReview, TruncateForReason(firstNonEmpty ?? resp));
        }

        private static string TruncateForReason(string s, int max = 400)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            var t = s.Trim();
            if (t.Length <= max) return t;
            var trimmed = t.Substring(0, max);
            var lastSpace = trimmed.LastIndexOf(' ');
            if (lastSpace > 0) trimmed = trimmed.Substring(0, lastSpace);
            return trimmed + "...";
        }

        private static DecisionAction MapToAction(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return DecisionAction.NeedsHumanReview;
            var v = s.Trim().ToLowerInvariant();
            return v switch
            {
                "accept" => DecisionAction.Accept,
                "reject" => DecisionAction.Reject,
                "merge" => DecisionAction.Merge,
                "append" => DecisionAction.Append,
                "human" or "needs_human" or "needs_human_review" => DecisionAction.NeedsHumanReview,
                _ => DecisionAction.NeedsHumanReview
            };
        }
        
        // Helper accessor used by diagnostics controller to read the in-memory abort counter.
        public static long GetMissingCollectionAbortCount() => Interlocked.Read(ref _decisionAbortMissingCollectionCount);

        private string BuildPrompt(string canonical, string neighbors)
        {
            // Prefer an external prompt file (Docs/LibrarianDecisionPrompt.md) with explicit tokens:
            // {{CANONICAL}} and {{NEIGHBORS}}. If file is missing, fall back to the inline prompt.
            try
            {
                var contentRoot = _env.ContentRootPath ?? AppContext.BaseDirectory;
                var promptPath = Path.Combine(contentRoot, "Docs", "LibrarianDecisionPrompt.md");
                if (File.Exists(promptPath))
                {
                    // If explicit tokens present, replace them.
                    var md = File.ReadAllText(promptPath);
                    if (md.Contains("{{CANONICAL}}") || md.Contains("{{NEIGHBORS}}"))
                    {
                        md = md.Replace("{{CANONICAL}}", canonical ?? string.Empty);
                        md = md.Replace("{{NEIGHBORS}}", neighbors ?? string.Empty);
                        return md;
                    }

                    // If no explicit tokens, try to insert at a "Context:" marker by combining canonical+neighbors.
                    var marker = "Context:";
                    var idx = md.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                    if (idx >= 0)
                    {
                        var before = md.Substring(0, idx + marker.Length);
                        var after = md.Substring(idx + marker.Length);
                        var combined = new StringBuilder();
                        combined.AppendLine("Canonical:");
                        combined.AppendLine(canonical ?? string.Empty);
                        combined.AppendLine();
                        combined.AppendLine(neighbors ?? string.Empty);
                        return before + "\n\n" + combined.ToString() + "\n\n" + after;
                    }

                    // Fallback: append combined block at the end
                    return md + "\n\nCanonical:\n" + (canonical ?? string.Empty) + "\n\n" + (neighbors ?? string.Empty);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex,
                    "BuildPrompt: failed to load external prompt file; falling back to inline prompt.");
            }

            // Inline fallback prompt (keeps previous behavior if Docs file not present)
            var sbFallback = new StringBuilder();
            sbFallback.AppendLine(
                "You are the Librarian assistant. Decide whether the provided revelation should be archived, merged into existing material, appended, rejected, or flagged for human review.");
            sbFallback.AppendLine();
            sbFallback.AppendLine(
                "Output MUST be a JSON object with keys: decision (Accept|Reject|Merge|Append|NeedsHumanReview) and reasoning (short string).");
            sbFallback.AppendLine();
            sbFallback.AppendLine("Canonical:");
            sbFallback.AppendLine(canonical ?? string.Empty);
            sbFallback.AppendLine();
            sbFallback.AppendLine("Nearby contexts:");
            sbFallback.AppendLine(neighbors ?? string.Empty);
            sbFallback.AppendLine();
            sbFallback.AppendLine(
                "Provide concise, factual reasoning. Default to lenient: only reject if clearly redundant or irrelevant. Favor 'Accept' or 'Merge' when in doubt.");
            return sbFallback.ToString();
        }
    }
}