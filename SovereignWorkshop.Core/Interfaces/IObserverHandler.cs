using SovereignWorkshop.Core.Domain;

namespace SovereignWorkshop.Core.Interfaces;

public record PreFlightResult(
    bool Success,
    string? Error,
    ActiveBlueprintState? GroundedBlueprint);

public record FinalizePlanResult(
    bool Success,
    string? Error,
    ActiveBlueprintState? Blueprint);

public record ExploreCodebaseResult(
    string Findings,
    int Iterations,
    bool HitMaxIterations);

public interface IObserverHandler
{
    Task<PreFlightResult> RunPreFlightGroundingAsync(ActiveBlueprintState blueprint, CancellationToken ct = default);
    Task<FinalizePlanResult> FinalizePlanAsync(string draftMarkdown, Dictionary<string, Func<string, CancellationToken, Task<string>>> builtInTools, CancellationToken ct = default);
    Task<ExploreCodebaseResult> ExploreCodebaseAsync(string query, CancellationToken ct = default);
    Task<MilestoneReviewResult> ReviewMilestoneChangesAsync(int milestoneOrder, string milestoneDescription, List<string> targetFiles, string? focusChainXml, CancellationToken ct = default);
    Task<ExecutionReviewResult> ReviewFullExecutionAsync(ActiveBlueprintState blueprint, string unifiedDiff, string buildOutput, CancellationToken ct = default);
    Task SavePrimaryContextAsync(Guid blueprintId, CancellationToken ct = default);
    Task RestorePrimaryContextAsync(Guid blueprintId, CancellationToken ct = default);
    Task<ErrorAnalysisResult> AnalyzeErrorsAsync(ActiveBlueprintState blueprint, List<CompilerError> errors, CancellationToken ct = default);
    Task<ObserverChatResult> ChatWithObserverAsync(string userMessage, List<string>? conversationHistory, CancellationToken ct = default);
}
