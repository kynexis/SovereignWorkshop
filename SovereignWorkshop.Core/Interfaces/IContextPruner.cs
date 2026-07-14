using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Core.Interfaces;

/// <summary>
/// In-loop context pruning for agentic execution. Replaces oversized tool outputs
/// with lightweight anchors to keep the conversation history within token budget.
/// </summary>
public interface IContextPruner
{
    /// <summary>
    /// Estimate total tokens for a list of LLMMessages using char/4 heuristic.
    /// </summary>
    int EstimateTokens(List<LLMMessage> history);

    /// <summary>
    /// Prune oversized tool outputs in-place. Returns the number of messages pruned.
    /// Tool messages are identified by their metadata prefix. Messages already pruned are skipped.
    /// </summary>
    int Prune(List<LLMMessage> history, int maxOutputChars);
}
