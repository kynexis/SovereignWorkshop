namespace SovereignWorkshop.Core.Interfaces;

/// <summary>
/// Minimal archive store abstraction. Implement this with EF Core or any DB you like.
/// - CreateArchiveVolumeAsync: creates a new logical archive volume row and returns identifying info.
/// - AppendToVolumeAsync: appends a JSON line or text to the volume (you can store lines in a child table or as a single large text).
/// - AppendRollingSummaryAsync: store the rolling summary text for the conversation.
/// </summary>
public interface IArchiveStore
{
    Task<ArchiveVolumeInfo> CreateArchiveVolumeAsync(string? conversationId, CancellationToken cancellationToken = default);
    Task AppendToVolumeAsync(Guid volumeId, string jsonLine, CancellationToken cancellationToken = default);
    Task AppendRollingSummaryAsync(string? conversationId, string summaryText, CancellationToken cancellationToken = default);
}

public sealed record ArchiveVolumeInfo(Guid VolumeId, string? ConversationId, DateTime CreatedUtc);