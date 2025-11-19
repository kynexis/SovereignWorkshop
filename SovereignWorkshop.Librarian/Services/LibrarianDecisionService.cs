using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Interfaces;
using SovereignWorkshop.Librarian.Repositories;

namespace SovereignWorkshop.Librarian.Services
{
    /// <summary>
    /// Simple Librarian Decision Service that calls the configured Ollama librarian model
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

        public LibrarianDecisionService(IHttpClientFactory httpFactory, IConfiguration cfg,
            ILogger<LibrarianDecisionService> logger, LibrarianRepository repo, LibrarianDbContext db,
            IEmbeddingProvider embeddingProvider, ChromaClient chroma)
        {
            _httpFactory = httpFactory;
            _cfg = cfg;
            _logger = logger;
            _repo = repo;
            _db = db;
            _embeddingProvider = embeddingProvider ?? throw new ArgumentNullException(nameof(embeddingProvider));
            _chroma = chroma ?? throw new ArgumentNullException(nameof(chroma));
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

            // Load model name from config: prefer "Ollama:Archivist:LibrarianModel", fallback to "Ollama:Archivist:LibrarianModel"
            var model = _cfg["Ollama:Archivist:LibrarianModel"] ??
                        _cfg["Ollama:LibrarianModel"] ?? _cfg["Ollama:Archivist:LibrarianModel"];
            if (string.IsNullOrWhiteSpace(model))
            {
                _logger.LogWarning(
                    "LibrarianDecisionService: No LibrarianModel configured; defaulting to NeedsHumanReview.");
                result.Reasoning = "No LibrarianModel configured.";
                return result;
            }

            var client = _httpFactory.CreateClient("Ollama.Archivist");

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

                    // determine collection name to query for neighbors: prefer the one on the Revelation->Part->Book chain
                    collectionName = rev.Part?.Book?.Title ?? collectionName;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "LibrarianDecisionService: could not load RevelationItem {Id} for contextual neighbors.", revelationItemId);
            }

            // Build a richer context using canonical + top neighbors from Chroma (if available).
            var contextBuilder = new StringBuilder();
            contextBuilder.AppendLine("Candidate Revelation:");
            contextBuilder.AppendLine(canonical ?? string.Empty);
            contextBuilder.AppendLine();
            contextBuilder.AppendLine("----");
            contextBuilder.AppendLine("Nearby existing contexts (from vector DB):");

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
                                    contextBuilder.AppendLine($"- Neighbor[{n}]: {t.ToString()?.Trim()}");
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

            var fullContext = contextBuilder.ToString();

            // Build a compact prompt — for production, load from a prompt template under Docs/
            var prompt = BuildPrompt(fullContext);

            var requestPayload = new
            {
                model = model,
                prompt = prompt,
                // Force synchronous single response (no streaming) for easier parsing and storage.
                stream = false,
                // Keep the call short: we only need reasoning + structured decision
                max_tokens = 512,
                temperature = 0.2
            };

            var json = JsonSerializer.Serialize(requestPayload);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");

            // Call the Ollama HTTP endpoint path for generation (assumes /api/generate or similar for your Ollama setup).
            // If your local Ollama endpoint expects a different route, adjust here.
            var resp = await client.PostAsync("/api/generate", content, cancellationToken).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogWarning("LibrarianDecisionService: Ollama returned {Status}: {Body}", resp.StatusCode, err);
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

        private string BuildPrompt(string context)
        {
            // Short built-in prompt. For production, load a prompt file from Docs/ and use a more structured output (JSON).
            var sb = new StringBuilder();
            sb.AppendLine("You are the Librarian assistant. Decide whether the provided revelation should be archived, merged into existing material, appended, rejected, or flagged for human review.");
            sb.AppendLine();
            sb.AppendLine("Output MUST be a JSON object with keys: decision (Accept|Reject|Merge|Append|NeedsHumanReview) and reasoning (short string).");
            sb.AppendLine();
            sb.AppendLine("Context:");
            sb.AppendLine(context);
            sb.AppendLine();
            sb.AppendLine("Provide concise, factual reasoning. Default to lenient: only reject if clearly redundant or irrelevant. Favor 'Accept' or 'Merge' when in doubt.");
            return sb.ToString();
        }
    }
}