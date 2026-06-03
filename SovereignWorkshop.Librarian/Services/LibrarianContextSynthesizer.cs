using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Librarian.Services
{
    /// <summary>
    /// Response from the Librarian context synthesis endpoint.
    /// </summary>
    public sealed class SynthesisResponse
    {
        /// <summary>
        /// The synthesized context string ready for injection into the chat prompt.
        /// </summary>
        public string SynthesizedContext { get; set; } = string.Empty;

        /// <summary>
        /// Number of chunks that were synthesized.
        /// </summary>
        public int ChunksProcessed { get; set; }

        /// <summary>
        /// Token count estimate of the synthesized output.
        /// </summary>
        public int EstimatedTokens { get; set; }

        /// <summary>
        /// Latency in milliseconds for the synthesis operation.
        /// </summary>
        public long LatencyMs { get; set; }
    }
    
    /// <summary>
    /// Interface for context synthesis using the Librarian's 4B LLM.
    /// </summary>
    public interface ILibrarianContextSynthesizer
    {
        Task<SynthesisResponse> SynthesizeAsync(
            List<string> chunks,
            CancellationToken cancellationToken = default);

        Task<string> SynthesizeQueryAsync(
            string rawQuery,
            CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Uses the Librarian's 4B LLM to synthesize a set of retrieved chunks into a cohesive context summary.
    /// This runs on System B to offload the heavy 27B model on System A.
    /// </summary>
    public class LibrarianContextSynthesizer : ILibrarianContextSynthesizer
    {
        private readonly ILLMClient _llmClient;
        private readonly ILogger<LibrarianContextSynthesizer> _logger;
        private readonly int _targetSlotId;
        private readonly int _maxSynthesisTokens;

        public LibrarianContextSynthesizer(
            ILLMClient llmClient,
            ILogger<LibrarianContextSynthesizer> logger,
            IConfiguration configuration)
        {
            _llmClient = llmClient ?? throw new ArgumentNullException(nameof(llmClient));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _targetSlotId = configuration.GetValue<int>("Librarian:SynthesisSlotId", 0);
            _maxSynthesisTokens = configuration.GetValue<int>("Librarian:MaxSynthesisTokens", 2048);
        }
        
        /// <summary>
        /// Synthesizes the raw query into an optimized form for vector search retrieval/reranking.
        /// </summary>
        public async Task<string> SynthesizeQueryAsync(
            string rawQuery,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(rawQuery))
            {
                return string.Empty;
            }

            try
            {
                var systemPrompt = "You are a query optimizer. The user has provided a long, multi-topic message. Extract the core informational intent into a single, concise sentence suitable for vector search retrieval. Ignore conversational filler. Do not add external knowledge.";

                var request = new LLMRequest
                {
                    History = new List<LLMMessage>
                    {
                        new LLMMessage { Role = "system", Content = systemPrompt },
                        new LLMMessage { Role = "user", Content = rawQuery }
                    },
                    ModelSettings = new ModelSettings
                    {
                        Prompt = new PromptSettings
                        {
                            SlotId = _targetSlotId,
                            Temperature = 0.4f, // query extraction benefits from lower, more deterministic temperature
                            MaxTokens = 256,    // concise output of a single sentence
                            TopP = 0.85f,
                            TopK = 20,
                            FrequencyPenalty = 1f,
                            Stream = false,
                            CachePrompt = false,
                            Thinking = false
                        }
                    }
                };

                var result = await _llmClient.GetResponseAsync(request, cancellationToken).ConfigureAwait(false);
                return result?.Content?.Trim() ?? string.Empty;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Query synthesis failed; returning raw query as fallback.");
                return rawQuery;
            }
        }

        /// <summary>
        /// Synthesizes retrieved chunks into a coherent context summary using the Librarian 4B model.
        /// This method only summarizes the chunks; relevance filtering is handled by the RerankerService.
        /// </summary>
        public async Task<SynthesisResponse> SynthesizeAsync(
            List<string> chunks,
            CancellationToken cancellationToken = default)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();

            if (chunks == null || !chunks.Any())
            {
                return new SynthesisResponse
                {
                    SynthesizedContext = string.Empty,
                    ChunksProcessed = 0,
                    EstimatedTokens = 0,
                    LatencyMs = sw.ElapsedMilliseconds
                };
            }

            var effectiveChunks = chunks
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim())
                .Distinct()
                .ToList();

            if (!effectiveChunks.Any())
            {
                return new SynthesisResponse
                {
                    SynthesizedContext = string.Empty,
                    ChunksProcessed = 0,
                    EstimatedTokens = 0,
                    LatencyMs = sw.ElapsedMilliseconds
                };
            }

            try
            {
                var systemContent = BuildSynthesisPrompt(effectiveChunks);

                var request = new LLMRequest
                {
                    History = new List<LLMMessage>
                    {
                        new LLMMessage { Role = "system", Content = systemContent },
                        new LLMMessage { Role = "user", Content = "Synthesize the provided context" }
                    },
                    ModelSettings = new ModelSettings
                    {
                        Prompt = new PromptSettings
                        {
                            SlotId = _targetSlotId,
                            Temperature = 0.7f,
                            MaxTokens = _maxSynthesisTokens,
                            TopP = 0.85f,
                            TopK = 20,
                            FrequencyPenalty = 1f,
                            Stream = false,
                            CachePrompt = false,
                            Thinking = false
                        }
                    }
                };

                var result = await _llmClient.GetResponseAsync(request, cancellationToken).ConfigureAwait(false);

                sw.Stop();

                var synthesized = result?.Content?.Trim() ?? string.Empty;
                var estimatedTokens = synthesized.Length / 4; // rough estimate

                _logger.LogInformation(
                    "Context synthesis complete: {Chunks} chunks -> ~{Tokens} tokens in {Ms}ms",
                    effectiveChunks.Count,
                    estimatedTokens,
                    sw.ElapsedMilliseconds);

                return new SynthesisResponse
                {
                    SynthesizedContext = synthesized,
                    ChunksProcessed = effectiveChunks.Count,
                    EstimatedTokens = estimatedTokens,
                    LatencyMs = sw.ElapsedMilliseconds
                };
            }
            catch (Exception ex)
            {
                sw.Stop();
                _logger.LogError(ex, "Context synthesis failed; returning raw chunks as fallback.");

                // Fallback: return raw chunks joined with separators
                var fallback = string.Join("\n\n---\n\n", effectiveChunks);

                return new SynthesisResponse
                {
                    SynthesizedContext = fallback,
                    ChunksProcessed = effectiveChunks.Count,
                    EstimatedTokens = fallback.Length / 4,
                    LatencyMs = sw.ElapsedMilliseconds
                };
            }
        }

        private string BuildSynthesisPrompt(List<string> chunks)
        {
            var chunksText = string.Join("\n---\n", chunks.Select((c, i) =>
                $"<chunk_{i}>\n{c}\n</chunk_{i}>"));

            return $@"You are an expert technical synthesizer. Your task is to extract and consolidate the key facts, definitions, and code patterns from the provided context chunks into a single, dense paragraph.

Rules:

    Strict Fidelity: Only include information explicitly present in the source text. Do not infer, speculate, or add external knowledge.

    Density over Narrative: Prioritize technical accuracy and density of information over narrative flow or conversational tone. Remove fluff, greetings, and redundant examples.

    Structure: If multiple distinct topics are present in the chunks, separate them clearly with bullet points or short sentences within the single block. Do not use markdown headers.

Context Chunks:
{chunksText}";
        }
    }
}