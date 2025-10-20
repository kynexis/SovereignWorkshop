namespace SovereignWorkshopServer.Models;

public class RollingSummary
{
    public Guid Id { get; set; }
    public string? ConversationId { get; set; }
    public string SummaryText { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}