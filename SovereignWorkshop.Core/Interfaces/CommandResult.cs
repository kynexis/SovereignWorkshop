namespace SovereignWorkshop.Core.Interfaces;

public record CommandResult(
    bool Success,
    string? Error,
    string? Output,
    string? BackgroundEvent
);
