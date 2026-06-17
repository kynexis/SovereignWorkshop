namespace SovereignWorkshop.Core.Domain;

public record DraftPlanResult(
    bool success,
    string? error,
    string? draftPath);
