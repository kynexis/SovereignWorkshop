using SovereignWorkshop.Core.Models.Domain;

namespace SovereignWorkshop.Core.Models.Chat;

// Unified streaming envelope structure returned directly over SignalR
public sealed record ChatStreamItem(
    string Type, // "Ack", "UserMessageAdded", "Token", "Error", "AssistantMessageAdded", "AudioReady"
    string? Token = null,
    ServerMessage? Message = null,
    ChatHubAck? Ack = null,
    string? ClientMessageId = null,
    string? AudioBase64 = null,
    int? AudioSampleRate = null,
    Guid[]? ArchivedMessageIds = null
);