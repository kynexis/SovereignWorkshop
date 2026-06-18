using SovereignWorkshop.Core.Domain;

namespace SovereignWorkshop.Core.Interfaces;

public record ExecutionResult(
    bool Success,
    string? Error,
    ActiveBlueprintState? FinalState,
    int CompletedMilestones,
    int TotalMilestones);

public interface IArtificerHandler
{
    /// <summary>
    /// Executes a single milestone from the active blueprint.
    /// </summary>
    Task<ExecutionResult> ExecuteMilestoneAsync(Guid blueprintId, int milestoneOrder, string? sessionId, CancellationToken ct = default);

    /// <summary>
    /// Executes all pending milestones sequentially from the active blueprint.
    /// </summary>
    Task<ExecutionResult> ExecuteFullBlueprintAsync(Guid blueprintId, string? sessionId, CancellationToken ct = default);

    /// <summary>
    /// Rolls back the current milestone's file changes using cached checkpoints.
    /// </summary>
    Task RollbackMilestoneAsync(Guid blueprintId, string? sessionId, CancellationToken ct = default);

    /// <summary>
    /// Re-applies the last rolled-back milestone's file changes.
    /// </summary>
    Task RedoMilestoneAsync(Guid blueprintId, string? sessionId, CancellationToken ct = default);
}
