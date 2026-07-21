using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Core.Interfaces;

/// <summary>
/// LLM-based context compaction. Summarizes conversation history to reduce token usage
/// while preserving key facts, decisions, and technical details.
/// </summary>
public interface IContextCompactor
{
    /// <summary>
    /// Compact conversation history by summarizing non-system, non-DoNotSummarize messages.
    /// Returns the summary text and indices of messages that should be removed from history.
    /// </summary>
    Task<ContextCompactionResult> CompactAsync(
        List<LLMMessage> history,
        int targetTokenBudget,
        CancellationToken ct);
}
