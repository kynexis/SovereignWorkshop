namespace SovereignWorkshop.Core.Models.Chat;

// Lightweight ack returned to hub caller
public sealed record ChatHubAck(Guid SessionId, string? SessionName, string? ClientMessageId);