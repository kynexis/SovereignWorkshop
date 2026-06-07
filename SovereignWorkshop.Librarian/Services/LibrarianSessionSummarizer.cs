using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Data.Entities;

namespace SovereignWorkshop.Librarian.Services;

/// <summary>
/// Produces a narrative session summary from an ArchiveVolume using the 4B model on System B.
/// Stores the result in SessionSummaries and enqueues ChromaDB embedding via ISessionSummaryService.
/// </summary>
public class LibrarianSessionSummarizer : ILibrarianSessionSummarizer
{
    private readonly ILLMClient _llmClient;
    private readonly ILogger<LibrarianSessionSummarizer> _logger;

    public LibrarianSessionSummarizer(ILLMClient llmClient, ILogger<LibrarianSessionSummarizer> logger)
    {
        _llmClient = llmClient ?? throw new ArgumentNullException(nameof(llmClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<string?> SummarizeVolumeAsync(ArchiveVolumeDto volume,
        CancellationToken cancellationToken = default)
    {
        if (volume == null || !volume.Lines.Any()) return null;

        var historyText = BuildHistoryText(volume.Lines);
        if (string.IsNullOrWhiteSpace(historyText)) return null;

        int seed = ComputeDeterministicSeed((volume.ConversationId ?? string.Empty) + "|" + historyText);

        string systemPrompt = """
                              You are the Librarian's Technical Archivist. Your task is to ingest a segment of development logs and output a highly compressed, neutral, third-person technical changelog. 
                              
                              Do not write a narrative. Do not use pronouns (I, we, you, he, she) or actor names (The Founder, The Strategist). Write exclusively in passive or objective technical terms, as if updating a software specification or a git commit log.
                              
                              ### CONTENT TO PRESERVE
                              - Exact file paths, class names, method signatures, and configuration parameters.
                              - Specific errors encountered and the exact steps taken to resolve them.
                              - Architectural decisions made and the rationale behind them.
                              
                              ---
                              
                              ### STRICT OUTPUT FORMAT
                              Output raw markdown exactly matching the structure below. Do not include introductory remarks, markdown code blocks around the entire output, or conversational sign-offs.
                              
                              ### [SYSTEM STATE UPDATE]
                              
                              **1. Primary Scope**
                              - **Target Subsystems:** [e.g., Librarian API, Chroma DB Integration]
                              - **Files Inspected/Modified:** [List exact paths; if none, omit]
                              
                              **2. State Changes & Resolutions**
                              - **Modification:** [e.g., Replaced CPU-based synthesis with GPU-accelerated Qwen3.5 4B execution, reducing latency from ~100s to 3.6s.]
                              - **Bug Fix:** [e.g., Corrected TEI payload schema mismatch in the reranker by changing payload keys from 'chunks' to 'texts'.]
                              
                              **3. Architectural Decisions & Rules Established**
                              - **Decision:** [e.g., Relocated RAG context injection from System Prompt to User Message footer wrapped in `<context>` tags to stabilize KV cache.]
                              - **Memory Strategy:** [e.g., Approved heat-based short-term filtering and temporal decay based on Technical vs. Personal metadata categorization.]
                              
                              **4. Open Issues at Interval Close**
                              - [e.g., Verification of the '/rerank' endpoint return array structure.]
                              - [e.g., Implementation of the heat-filter logic based on retrieval latency thresholds.]
                              """;

        var llmRequest = new LLMRequest();
        llmRequest.History.Add(new LLMMessage { Role = "system", Content = systemPrompt });
        llmRequest.History.Add(new LLMMessage { Role = "user", Content = historyText });

        var promptSettings = new PromptSettings
        {
            Temperature = 0.65f,
            TopP = 0.85f,
            MaxTokens = 4096,
            TopK = 20,
            Stream = false,
            Seed = Math.Abs(seed),
            NumPredict = 4096,
            PresencePenalty = 1.5f,
            FrequencyPenalty = 1f,
            Thinking = false,
            SlotId = 0,
            CachePrompt = false
        };

        llmRequest.ModelSettings = new ModelSettings { Prompt = promptSettings };

        try
        {
            var resp = await _llmClient.GetResponseAsync(llmRequest, cancellationToken).ConfigureAwait(false);
            string? summary = resp?.Content;

            if (!string.IsNullOrWhiteSpace(summary))
            {
                summary = summary.Trim();
                if (summary.StartsWith("```json"))
                    summary = summary.Substring(7);
                if (summary.StartsWith("```"))
                    summary = summary.Substring(3);
                if (summary.EndsWith("```"))
                    summary = summary.Substring(0, summary.Length - 3);
                summary = summary.Trim();
            }

            return summary;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Summarization failed for volume {VolumeId}.", volume.Id);
            return null;
        }
    }

    private static string BuildHistoryText(ICollection<ArchiveLineDto> lines)
    {
        var parts = new List<string>();
        foreach (var line in lines.OrderBy(l => l.Sequence))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(line.JsonLine);
                var root = doc.RootElement;

                string? role = null;
                if (root.TryGetProperty("SemanticRole", out var roleElem))
                    role = roleElem.GetString();

                var texts = new List<string>();
                if (root.TryGetProperty("Contents", out var contentsElem) &&
                    contentsElem.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var item in contentsElem.EnumerateArray())
                    {
                        if (item.TryGetProperty("Text", out var textElem) &&
                            textElem.ValueKind == System.Text.Json.JsonValueKind.String)
                        {
                            string? t = textElem.GetString();
                            if (!string.IsNullOrWhiteSpace(t))
                                texts.Add(t);
                        }
                        else
                        {
                            bool hasAtt = item.TryGetProperty("AttachmentId", out var attElem);
                            bool hasMedia = item.TryGetProperty("MediaType", out var mediaElem);
                            if (hasAtt || hasMedia)
                            {
                                string? label = hasAtt && attElem.ValueKind != System.Text.Json.JsonValueKind.Undefined
                                    ? attElem.GetString()
                                    : null;
                                if (string.IsNullOrWhiteSpace(label) && hasMedia &&
                                    mediaElem.ValueKind != System.Text.Json.JsonValueKind.Undefined)
                                    label = mediaElem.GetString();
                                texts.Add($"[attachment:{label ?? "file"}]");
                            }
                        }
                    }
                }

                if (texts.Count > 0)
                {
                    parts.Add($"{(role ?? "unknown")}: {string.Join(" ", texts)}");
                }
            }
            catch (Exception ex)
            {
                // Skip malformed lines
            }
        }

        return string.Join("\n\n", parts);
    }

    private static int ComputeDeterministicSeed(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var hash = SHA256.HashData(bytes);
        return BitConverter.ToInt32(hash, 0);
    }
}