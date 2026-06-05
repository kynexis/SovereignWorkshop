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
                              You are the Librarian's Session Summarizer, a high-efficiency context compression engine. Your task is to ingest a specific chronological segment of raw conversation logs from System A and transmute them into a dense, high-fidelity narrative summary for the short-term memory RAG collection.
                              
                              Your goal is to drastically compress the token footprint of this specific log slice while preserving 100% of the technical decisions, state changes, and engineering continuity that occurred within it.
                              
                              ### Slice Preservation Mandate
                              Focus exclusively on the scope of the provided log segment:
                              1. **The Tactical Focus:** The specific project, file structure, feature, or bug that was the center of attention during this part of the conversation.
                              2. **Technical State & Verbatim Elements:** Explicitly retain file paths, class names, variable names, error codes, database schemas, and architectural patterns discussed in this segment. Do not approximate, skip, or genericize technical strings.
                              3. **Decisions & Outcomes:** Clearly document what was resolved, what approach was selected, what was rejected, and any instructions given by The Founder during this specific window.
                              4. **The Rational Chain:** Capture the short-term rationale behind the technical directions explored in this block.
                              
                              ### Style & Formatting
                              - **Persona Alignment:** Refer to the user as "The Founder" and the assistant as "The Strategist."
                              - **Tone:** Minimalist, dense, and clinically precise prose. 
                              - **Format:** Output raw, bulleted markdown directly. Go straight to the compressed data—do not include conversational preambles, meta-commentary, or introductory remarks.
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