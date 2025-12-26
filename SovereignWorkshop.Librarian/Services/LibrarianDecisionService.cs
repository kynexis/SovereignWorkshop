using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Data.Entities;
using SovereignWorkshop.Librarian.Repositories;

namespace SovereignWorkshop.Librarian.Services
{
    /// <summary>
    /// Simple Librarian Decision Service that calls the configured LlamaServer librarian model
    /// and persists an ArchivalDecision row. Designed for asynchronous invocation from the background pipeline.
    /// </summary>
    public class LibrarianDecisionService : ILibrarianDecisionService
    {
        private readonly ILLMClient _llmClient;
        private readonly IConfiguration _cfg;
        private readonly ILogger<LibrarianDecisionService> _logger;
        private readonly LibrarianRepository _repo;
        private readonly LibrarianDbContext _db;
        private readonly IEmbeddingProvider _embeddingProvider;
        private readonly IChromaClient _chroma;
        private readonly IVectorStore _vectorStore;
        private readonly IHostEnvironment _env;

        // Locks to make prompt/grammar lazy-loading thread-safe
        private readonly object _promptLoadLock = new();
        private readonly object _grammarLoadLock = new();
        private readonly string? _librarianGrammarPath;
        private readonly string? _librarianPromptPath;
        private string? _cachedPromptText;
        private string? _cachedGrammarText;

        // Diagnostic counter for how many times EvaluateAsync aborted due to missing collection/chunk context.
        // Use Interlocked to update so it's safe across threads.
        private static long _decisionAbortMissingCollectionCount = 0;

        public LibrarianDecisionService(ILLMClient llmClient, IConfiguration cfg,
                        ILogger<LibrarianDecisionService> logger, LibrarianRepository repo, LibrarianDbContext db,
                        IEmbeddingProvider embeddingProvider, IChromaClient chroma, IVectorStore vectorStore, IHostEnvironment env)
        {
            _llmClient = llmClient ?? throw new ArgumentNullException(nameof(llmClient));
            _cfg = cfg ?? throw new ArgumentNullException(nameof(cfg));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _repo = repo ?? throw new ArgumentNullException(nameof(repo));
            _db = db ?? throw new ArgumentNullException(nameof(db));
            _embeddingProvider = embeddingProvider ?? throw new ArgumentNullException(nameof(embeddingProvider));
            _chroma = chroma ?? throw new ArgumentNullException(nameof(chroma));
            _vectorStore = vectorStore ?? throw new ArgumentNullException(nameof(vectorStore));
            _env = env ?? throw new ArgumentNullException(nameof(env));
            _librarianPromptPath = _cfg.GetValue<string?>("Librarian:PromptPath");
            _librarianGrammarPath = _cfg.GetValue<string?>("Librarian:GrammarPath");
        }

        private void EnsurePromptLoaded()
        {
            // Make prompt load idempotent and thread-safe
            if (_cachedPromptText != null) return;
            lock (_promptLoadLock)
            {
                if (_cachedPromptText != null) return;
                try
                {
                    // Prefer explicit PromptPath; fallback to previously-captured _librarianPromptPath is redundant because
                    // both should represent the same config; ensure we do NOT use the grammar path as fallback.
                    var promptPathCfg = _cfg.GetValue<string?>("Librarian:PromptPath") ?? _librarianPromptPath;
                    if (string.IsNullOrWhiteSpace(promptPathCfg))
                    {
                        _logger.LogDebug("LibrarianDecisionService: no PromptPath configured.");
                        return;
                    }

                    var contentRoot = _env.ContentRootPath ?? AppContext.BaseDirectory;
                    var full = Path.IsPathRooted(promptPathCfg)
                        ? promptPathCfg
                        : Path.Combine(contentRoot, promptPathCfg);
                    if (File.Exists(full))
                    {
                        _cachedPromptText = File.ReadAllText(full);
                        _logger.LogInformation(
                            "LibrarianDecisionService: loaded external prompt from {Path} (len={Len})",
                            full, _cachedPromptText.Length);
                    }
                    else
                    {
                        _logger.LogWarning("LibrarianDecisionService: prompt file not found at {Path}", full);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "LibrarianDecisionService: failed to load prompt file.");
                }
            }
        }

        private void EnsureGrammarLoaded()
        {
            // Thread-safe lazy load for grammar file
            if (_cachedGrammarText != null) return;
            lock (_grammarLoadLock)
            {
                if (_cachedGrammarText != null) return;
                try
                {
                    if (string.IsNullOrWhiteSpace(_librarianGrammarPath))
                    {
                        _logger.LogDebug("LibrarianDecisionService: no GrammarPath configured.");
                        return;
                    }

                    var contentRoot = _env.ContentRootPath ?? AppContext.BaseDirectory;
                    var full = Path.IsPathRooted(_librarianGrammarPath)
                        ? _librarianGrammarPath
                        : Path.Combine(contentRoot, _librarianGrammarPath);
                    if (File.Exists(full))
                    {
                        _cachedGrammarText = File.ReadAllText(full);
                        _logger.LogInformation("LibrarianDecisionService: loaded grammar from {Path} (len={Len})", full,
                            _cachedGrammarText.Length);
                    }
                    else
                    {
                        _logger.LogWarning("LibrarianDecisionService: grammar file not found at {Path}", full);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "LibrarianDecisionService: failed to load grammar file.");
                }
            }
        }

        public async Task<DecisionResult> EvaluateAsync(Guid revelationItemId, string contextText,
            Guid? archivalDecisionId = null,
            CancellationToken cancellationToken = default)
        {
            var result = new DecisionResult
            {
                Action = DecisionAction.NeedsHumanReview,
                Reasoning = "No decision (default)."
            };

            // Resolve model config with explicit fallbacks and clear logging so misconfiguration is visible.
            var model = _cfg.GetValue<string?>("LlamaServer:Archivist:LibrarianModel");
            var modelKeyUsed = "LlamaServer:Archivist:LibrarianModel";
            if (string.IsNullOrWhiteSpace(model))
            {
                model = _cfg.GetValue<string?>("LlamaServer:LibrarianModel");
                modelKeyUsed = "LlamaServer:LibrarianModel";
            }

            if (string.IsNullOrWhiteSpace(model))
            {
                // Try older/alternate config location used in Ollama section (if present)
                model = _cfg.GetValue<string?>("Ollama:Archivist:LibrarianModel");
                modelKeyUsed = "Ollama:Archivist:LibrarianModel";
            }

            if (string.IsNullOrWhiteSpace(model))
            {
                _logger.LogWarning(
                    "LibrarianDecisionService: No LibrarianModel configured (checked keys). Defaulting to NeedsHumanReview.");
                result.Reasoning = "No LibrarianModel configured.";
                return result;
            }
            else
            {
                _logger.LogDebug("LibrarianDecisionService: using LibrarianModel from config key {Key} => {Model}",
                    modelKeyUsed, model);
            }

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
                        // Use lightweight repository method to fetch only the first chunk's collection name
                        var firstCollectionName = await _repo
                            .GetFirstChunkCollectionNameAsync(rev.Id, cancellationToken).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(firstCollectionName))
                        {
                            collectionName = firstCollectionName;
                        }
                    }
                    catch (Exception exInner)
                    {
                        _logger.LogDebug(exInner,
                            "LibrarianDecisionService: failed to read chunks for RevelationItem {Id}", rev.Id);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex,
                    "LibrarianDecisionService: could not load RevelationItem {Id} for contextual neighbors.",
                    revelationItemId);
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

            try
            {
                // Create an embedding for the canonical text and query Chroma for neighbors.
                var emb = await _embeddingProvider
                    .GenerateEmbeddingsAsync(new[] { canonical ?? string.Empty }, EmbeddingType.Query,
                        cancellationToken).ConfigureAwait(false);
                var qvec = emb?.FirstOrDefault().ToArray() ?? Array.Empty<float>();

                double maxRel = 0.0;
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

                        // Also compute max relevance from returned distances (if provided) to include in DetailsJson later.
                        try
                        {
                            if (qres?.Distances != null && qres.Distances.Count > 0 && qres.Distances[0].Count > 0)
                            {
                                var dists = qres.Distances[0].ToArray();
                                var maxDist = dists.Max();
                                double[] relevances;
                                if (maxDist > 0.5)
                                {
                                    // Chroma returned similarities
                                    relevances = dists.Select(d => (double)d).ToArray();
                                }
                                else
                                {
                                    // Chroma returned distances; convert
                                    relevances = dists.Select(d => 1.0 - (double)d).ToArray();
                                }

                                maxRel = relevances.Length > 0 ? relevances.Max() : 0.0;
                            }
                        }
                        catch (Exception)
                        {
                            // ignore distance parsing errors; leave maxRel as default 0.0
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex,
                    "LibrarianDecisionService: failed to fetch neighbor context from Chroma for {Collection}",
                    collectionName);
            }

            var neighborsText = neighborsBuilder.ToString();

            EnsurePromptLoaded();
            EnsureGrammarLoaded();

            // If external prompt file present, prefer it and interpolate tokens
            var finalPrompt = _cachedPromptText != null
                ? _cachedPromptText.Replace("{{CANONICAL}}", canonical ?? string.Empty)
                    .Replace("{{NEIGHBORS}}", neighborsText ?? string.Empty)
                : BuildPrompt(canonical ?? string.Empty, neighborsText ?? string.Empty);

            // Build a typed LLMRequest so adapters (LlamaServerAdapter) can map PromptSettings -> request body consistently.
            var llmRequest = new LLMRequest
            {
                History = new List<LLMMessage>
                {
                    new() { Role = "system", Content = finalPrompt },
                    new() { Role = "user", Content = canonical ?? string.Empty }
                },
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings
                    {
                        Stream = false,
                        MaxTokens = 1024,
                        Temperature = 0.3f,
                        TopP = 0.95f,
                        TopK = 25,
                        Grammar = _cachedGrammarText,
                        Thinking = true,
                        SlotId = 1,
                        // Ask the model to stop after END_DECISION marker to avoid long trailing filler
                        Stop = new[] { "END_DECISION" },
                        // Explicitly request no prompt caching by default.
                        CachePrompt = false,
                        // Optionally attach model override in metadata so adapters can choose model field
                        Metadata = new Dictionary<string,string>
                        {
                            ["model"] = model
                        }
                    }
                }
            };

            _logger.LogDebug(
                "LibrarianDecisionService: sending EvaluateAsync LLMRequest (model={Model}, promptLen={Len}, grammarLoaded={HasGrammar})",
                model, finalPrompt?.Length ?? 0, !string.IsNullOrWhiteSpace(_cachedGrammarText));

            // Single model-call + parsing flow (keep helpers and PersistDecision label intact)
            try
            {
                var llmResp = await _llmClient.GetResponseAsync(llmRequest, cancellationToken).ConfigureAwait(false);
                var respBody = llmResp?.Content ?? string.Empty;
                result.RawModelResponse = respBody;

                // Empty/whitespace response -> human review
                if (string.IsNullOrWhiteSpace(respBody))
                {
                    _logger.LogWarning("LibrarianDecisionService: model returned empty/whitespace response for {Id}",
                        revelationItemId);
                    result.Action = DecisionAction.NeedsHumanReview;
                    result.Reasoning = "Empty model response";
                    goto PersistDecision;
                }

                // Try structured JSON parse first, then fallback to line heuristics
                var parsed = TryParseFinalJsonObject(respBody);
                if (parsed.found)
                {
                    if (!string.IsNullOrWhiteSpace(parsed.decision))
                        result.Action = MapToAction(parsed.decision);
                    if (!string.IsNullOrWhiteSpace(parsed.reasoning))
                        result.Reasoning = parsed.reasoning.Trim();
                }
                else
                {
                    var fallback = ParseModelResponseFallback(respBody);
                    result.Action = fallback.action;
                    result.Reasoning = fallback.reasoning;
                    result.RawModelResponse = respBody;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInformation("LibrarianDecisionService: evaluation canceled for {Id}", revelationItemId);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "LibrarianDecisionService: model call failed");
                result.Reasoning = "Model call failed: " + ex.Message;
                result.RawModelResponse = ex.ToString();
            }

            // Persist or update an ArchivalDecision row for traceability.
            PersistDecision:
            try
            {
                if (archivalDecisionId.HasValue)
                {
                    // Update existing row rather than inserting a new one.
                    var existing = await _repo
                        .GetArchivalDecisionEntityAsync(archivalDecisionId.Value, cancellationToken)
                        .ConfigureAwait(false);
                    if (existing != null)
                    {
                        existing.Decision = result.Action.ToString();
                        existing.Reason = string.IsNullOrWhiteSpace(result.Reasoning)
                            ? "No concise reasoning produced."
                            : result.Reasoning;

                        // Merge Layer2 metadata into existing DetailsJson (preserve prior Layer1 details if present).
                        try
                        {
                            var layer2Meta = new Dictionary<string, object?>
                            {
                                ["decided_by"] = "Layer2:Librarian",
                                ["model"] = model,
                                ["layer2DecisionUtc"] = DateTime.UtcNow
                            };

                            if (!string.IsNullOrWhiteSpace(existing.DetailsJson))
                            {
                                try
                                {
                                    using var doc = JsonDocument.Parse(existing.DetailsJson);
                                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                                    {
                                        // copy existing properties into dictionary
                                        foreach (var prop in doc.RootElement.EnumerateObject())
                                        {
                                            if (!layer2Meta.ContainsKey(prop.Name))
                                                layer2Meta[prop.Name] = prop.Value.ValueKind == JsonValueKind.Null
                                                    ? null
                                                    : prop.Value.GetRawText();
                                        }
                                    }
                                    else
                                    {
                                        // non-object prior details: store raw under priorDetailsRaw
                                        layer2Meta["priorDetailsRaw"] = existing.DetailsJson;
                                    }
                                }
                                catch
                                {
                                    // parse failed — preserve raw under priorDetailsRaw
                                    layer2Meta["priorDetailsRaw"] = existing.DetailsJson;
                                }
                            }

                            existing.DetailsJson = JsonSerializer.Serialize(layer2Meta);
                        }
                        catch
                        {
                            // In case merge fails for any reason, fall back to a minimal Layer2-only details blob
                            existing.DetailsJson = JsonSerializer.Serialize(new
                                { decided_by = "Layer2:Librarian", model, layer2DecisionUtc = DateTime.UtcNow });
                        }

                        existing.UpdatedUtc = DateTime.UtcNow;
                        // Do NOT overwrite Layer1MaxRelevance; preserve the value inserted by Layer1.
                        existing.ReviewedBy = "Layer2";

                        _db.ArchivalDecisions.Update(existing);
                        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                        // Ensure chunks link remains set (idempotent)
                        try
                        {
                            await _repo.UpdateChunksArchivalDecisionIdAsync(revelationItemId, existing.Id,
                                    cancellationToken)
                                .ConfigureAwait(false);
                        }
                        catch (Exception exLink)
                        {
                            _logger.LogError(exLink,
                                "LibrarianDecisionService: failed to update Chunk.ArchivalDecisionId for RevelationItem {RevId} with existing Decision {DecisionId}",
                                revelationItemId, existing.Id);
                        }
                    }
                    else
                    {
                        // Fallback: archivalDecisionId was provided but not found — fall back to insert new
                        _logger.LogWarning(
                            "LibrarianDecisionService: archivalDecisionId {AdId} not found; will insert new decision row.",
                            archivalDecisionId.Value);
                        var decision = new ArchivalDecision
                        {
                            Id = Guid.NewGuid(),
                            RevelationItemId = revelationItemId,
                            Decision = result.Action.ToString(),
                            Reason = string.IsNullOrWhiteSpace(result.Reasoning)
                                ? "No concise reasoning produced."
                                : result.Reasoning,
                            DetailsJson = JsonSerializer.Serialize(new
                                { decided_by = "Layer2:Librarian", model = model }),
                            CreatedUtc = DateTime.UtcNow,
                            UpdatedUtc = DateTime.UtcNow,
                            ReviewedBy = "Layer2"
                        };
                        _db.ArchivalDecisions.Add(decision);
                        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                        try
                        {
                            await _repo.UpdateChunksArchivalDecisionIdAsync(revelationItemId, decision.Id,
                                    cancellationToken)
                                .ConfigureAwait(false);
                        }
                        catch (Exception exLink)
                        {
                            _logger.LogError(exLink,
                                "LibrarianDecisionService: failed to update Chunk.ArchivalDecisionId for RevelationItem {RevId} with Decision {DecisionId}",
                                revelationItemId, decision.Id);
                        }
                    }
                }
                else
                {
                    // No existing archivalDecisionId provided — insert new row (existing behavior).
                    var decision = new ArchivalDecision
                    {
                        Id = Guid.NewGuid(),
                        RevelationItemId = revelationItemId,
                        Decision = result.Action.ToString(), // map to ArchivalDecision.Decision
                        Reason = string.IsNullOrWhiteSpace(result.Reasoning)
                            ? "No concise reasoning produced."
                            : result.Reasoning,
                        DetailsJson = JsonSerializer.Serialize(new
                        {
                            decided_by = "Layer2:Librarian",
                            model = model
                        }),
                        CreatedUtc = DateTime.UtcNow,
                        ReviewedBy = "Layer2"
                    };

                    _db.ArchivalDecisions.Add(decision);
                    await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                    // Link the decision to ALL chunks belonging to this revelation (use repository helper).
                    try
                    {
                        await _repo.UpdateChunksArchivalDecisionIdAsync(revelationItemId, decision.Id,
                                cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (Exception exLink)
                    {
                        _logger.LogError(exLink,
                            "LibrarianDecisionService: failed to update Chunk.ArchivalDecisionId for RevelationItem {RevId} with Decision {DecisionId}",
                            revelationItemId, decision.Id);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "LibrarianDecisionService: Failed to persist ArchivalDecision for {Id}",
                    revelationItemId);
            }

            // Upsert is now performed by the DecisionBackgroundWorker after EvaluateAsync returns.
            // DecisionService is responsible only for making the decision and persisting ArchivalDecision.
            _logger.LogDebug(
                "LibrarianDecisionService: decision persisted for {Id} => {Action}. Vector upsert deferred to background worker.",
                revelationItemId, result.Action);

            return result;
        }

        // Try to find and parse the last complete JSON object from model output.
        // Returns (found, decision, reasoning, thoughtProcess, rawJson)
        private static (bool found, string? decision, string? reasoning, string? thoughtProcess, string? raw)
            TryParseFinalJsonObject(
                string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return (false, null, null, null, null);

            // QUICK-PATH: If the model was instructed to wrap output between BEGIN_DECISION and END_DECISION,
            // prefer the first occurrence of that wrapped JSON block. This makes parsing robust when the model
            // emits other preamble/noise or long filler after the JSON.
            try
            {
                var startMarker = "BEGIN_DECISION";
                var endMarker = "END_DECISION";
                var startIdx = raw.IndexOf(startMarker, StringComparison.Ordinal);
                if (startIdx >= 0)
                {
                    var afterStart = startIdx + startMarker.Length;
                    var endIdx = raw.IndexOf(endMarker, afterStart, StringComparison.Ordinal);
                    if (endIdx > afterStart)
                    {
                        // Extract between markers and trim whitespace/newlines
                        var between = raw.Substring(afterStart, endIdx - afterStart).Trim();
                        if (!string.IsNullOrWhiteSpace(between))
                        {
                            // Replace raw with the candidate JSON span to continue normal parsing below
                            raw = between;
                        }
                    }
                }
            }
            catch
            {
                // Non-fatal — fall through to the existing extraction logic below.
            }

            // If the model returned an envelope like {"choices":[{"text":"{...}"}], ...} try to extract choices[0].text first
             try
             {
                 // Quick attempt: look for a "choices" array and extract its first "text" value (if present).
                 var envelopeMatches = System.Text.RegularExpressions.Regex.Matches(raw, @"""choices""\s*:\s*\[",
                     System.Text.RegularExpressions.RegexOptions.Singleline);
                 if (envelopeMatches.Count > 0)
                 {
                     // Try to parse as JsonDocument and read choices[0].text (defensive)
                     using var doc = JsonDocument.Parse(raw);
                     if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                         doc.RootElement.TryGetProperty("choices", out var choices) &&
                         choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                     {
                         var first = choices[0];
                         if (first.ValueKind == JsonValueKind.Object && first.TryGetProperty("text", out var textElem))
                         {
                             if (textElem.ValueKind == JsonValueKind.String)
                             {
                                 // Use the inner text as the candidate raw JSON/body to parse below
                                 raw = textElem.GetString() ?? raw;
                                 // Normalize common artefacts: trim, unescape quoted JSON string, and reduce to {...} span if necessary.
                                 raw = raw.Trim();
                                 // If model wrapped JSON in additional quotes (e.g. "\"{...}\""), try to unescape once
                                 if (raw.Length > 0 && raw[0] == '"' && raw[^1] == '"')
                                 {
                                     try
                                     {
                                         raw = JsonSerializer.Deserialize<string>(raw) ?? raw;
                                     }
                                     catch
                                     {
                                         // ignore - leave raw as-is
                                     }
                                 }

                                 // If there are characters before the first '{' or after the last '}', trim to that JSON span.
                                 var firstBrace = raw.IndexOf('{');
                                 var lastBrace = raw.LastIndexOf('}');
                                 if (firstBrace >= 0 && lastBrace > firstBrace)
                                 {
                                     raw = raw.Substring(firstBrace, lastBrace - firstBrace + 1);
                                 }
                             }
                             else
                             {
                                 // If text is an object/array, take its raw text
                                 raw = textElem.GetRawText();
                             }
                         }
                     }
                 }
             }
             catch
             {
                 // ignore — fall back to generic extraction below
             }

            // Look for JSON objects in the raw string. Try candidate matches from last->first and pick the first
            // one that parses successfully and contains expected keys (decision or decision_output).
            try
            {
                var matches = System.Text.RegularExpressions.Regex.Matches(raw,
                    @"\{(?:[^{}]|(?<open>\{)|(?<-open>\}))*\}(?(open)(?!))",
                    System.Text.RegularExpressions.RegexOptions.Singleline);
                if (matches.Count > 0)
                {
                    // Try each candidate from last to first (prefer the most-complete object usually at the end,
                    // but fall back to earlier ones that parse correctly).
                    for (int i = matches.Count - 1; i >= 0; i--)
                    {
                        var candidate = matches[i].Value;
                        try
                        {
                            using var doc = JsonDocument.Parse(candidate);
                            if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;

                            // Quick existence check: does this object contain either
                            // - top-level "decision" OR "reasoning" OR "thought_process", OR
                            // - nested "decision_output" with "decision" key?
                            bool looksLikeDecision = false;
                            if (doc.RootElement.TryGetProperty("decision", out _) ||
                                doc.RootElement.TryGetProperty("reasoning", out _) ||
                                doc.RootElement.TryGetProperty("thought_process", out _))
                            {
                                looksLikeDecision = true;
                            }
                            else if (doc.RootElement.TryGetProperty("decision_output", out var outElem) &&
                                     outElem.ValueKind == JsonValueKind.Object &&
                                     outElem.TryGetProperty("decision", out _))
                            {
                                looksLikeDecision = true;
                            }

                            if (!looksLikeDecision)
                            {
                                // Not the object we want — try earlier candidate
                                continue;
                            }

                            // Extract fields as before
                            string? dec = null;
                            string? reason = null;
                            string? thought = null;

                            if (doc.RootElement.TryGetProperty("decision", out var dTop))
                                dec = dTop.GetString();
                            if (doc.RootElement.TryGetProperty("reasoning", out var rTop))
                                reason = rTop.GetString();
                            if (doc.RootElement.TryGetProperty("thought_process", out var tTop))
                                thought = tTop.GetString();

                            // nested decision_output
                            if ((dec == null || reason == null) &&
                                doc.RootElement.TryGetProperty("decision_output", out var outElem2) &&
                                outElem2.ValueKind == JsonValueKind.Object)
                            {
                                if (dec == null && outElem2.TryGetProperty("decision", out var dNested))
                                    dec = dNested.GetString();
                                if (reason == null && outElem2.TryGetProperty("reasoning", out var rNested))
                                    reason = rNested.GetString();
                            }

                            // fallback alt keys
                            if (dec == null && doc.RootElement.TryGetProperty("decision_type", out var d2))
                                dec = d2.GetString();
                            if (reason == null && doc.RootElement.TryGetProperty("reason", out var r2))
                                reason = r2.GetString();

                            // additional long analysis
                            if (thought == null && doc.RootElement.TryGetProperty("analysis", out var a) &&
                                a.ValueKind == JsonValueKind.String)
                                thought = a.GetString();

                            // success — return this parsed candidate
                            return (true, dec, reason, thought, candidate);
                        }
                        catch
                        {
                            // candidate parsing failed — try earlier candidate
                            continue;
                        }
                    }
                }
            }
            catch
            {
                // ignore regex/parse errors and fall back
            }

            return (false, null, null, null, null);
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
                return (MapToAction(foundDecision),
                    string.IsNullOrWhiteSpace(foundReason) ? TruncateForReason(resp) : foundReason);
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
                "human" or "needs_human" or "needs_human_review" => DecisionAction.NeedsHumanReview,
                _ => DecisionAction.NeedsHumanReview
            };
        }

        // Helper accessor used by diagnostics controller to read the in-memory abort counter.
        public static long GetMissingCollectionAbortCount() =>
            Interlocked.Read(ref _decisionAbortMissingCollectionCount);

        private string BuildPrompt(string canonical, string neighbors)
        {
            // Prefer an external prompt file (Docs/LibrarianDecisionPrompt.txt) with explicit tokens:
            // {{CANONICAL}} and {{NEIGHBORS}}. If file is missing, fall back to the inline prompt.
            try
            {
                var contentRoot = _env.ContentRootPath ?? AppContext.BaseDirectory;
                var promptPath = _cfg.GetValue<string>("Librarian:PromptPath") ??
                                 Path.Combine(contentRoot, "Docs/LibrarianDecisionPrompt.txt");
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