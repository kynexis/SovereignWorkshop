namespace SovereignWorkshop.Core.Models.Weaver;

public class RollingSummaryDto
{
    public Guid Id { get; set; }
    public string? ConversationId { get; set; }
    public string SummaryText { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}