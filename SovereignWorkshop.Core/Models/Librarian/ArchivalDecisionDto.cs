namespace SovereignWorkshop.Core.Models.Librarian;

public class ArchivalDecisionDto
{
    public Guid Id { get; set; }
    public Guid? RevelationItemId { get; set; }
    public string Decision { get; set; } = string.Empty;
    public string? Reason { get; set; }
    // Keep full json for admin APIs; for list endpoints you might return DetailsSummary instead.
    public string? DetailsJson { get; set; }
    // Parsed, typed details (optional - populated by mapper when possible)
    public DecisionDetails? ParsedDetails { get; set; }
    public DateTime CreatedUtc { get; set; }
    
    public DateTime? UpdatedUtc { get; set; }
    public string? ReviewedBy { get; set; }

    // Optional presentation helpers
    public string? DetailsSummary { get; set; }
}