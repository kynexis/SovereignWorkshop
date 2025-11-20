namespace SovereignWorkshop.Core.Models.Weaver
{
    /// <summary>
    /// Lightweight DTO representing the status of a long-running migration operation.
    /// Kept intentionally minimal to avoid coupling.
    /// </summary>
    public record OperationStatusDto
    {
        public string OperationId { get; init; } = Guid.NewGuid().ToString();
        public string? State { get; init; } // e.g. "Queued", "Running", "Succeeded", "Failed"
        public int PercentComplete { get; init; }
        public string? Message { get; init; }
        public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
        public DateTimeOffset? LastUpdatedAt { get; init; }
    }
}