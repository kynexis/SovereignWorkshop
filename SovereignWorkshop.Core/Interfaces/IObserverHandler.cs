using SovereignWorkshop.Core.Domain;

namespace SovereignWorkshop.Core.Interfaces;

public record PreFlightResult(
    bool Success,
    string? Error,
    ActiveBlueprintState? GroundedBlueprint);

public interface IObserverHandler
{
    Task<PreFlightResult> RunPreFlightGroundingAsync(ActiveBlueprintState blueprint, CancellationToken ct = default);
    Task<ExplorerResult?> RunExplorerAsync(string query, string[]? toolNames, CancellationToken ct = default);
    Task SavePrimaryContextAsync(Guid blueprintId, CancellationToken ct = default);
    Task RestorePrimaryContextAsync(Guid blueprintId, CancellationToken ct = default);
    Task<ErrorAnalysisResult> AnalyzeErrorsAsync(ActiveBlueprintState blueprint, List<CompilerError> errors, CancellationToken ct = default);
}
