using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Models;

namespace SovereignWorkshop.Server.Repositories;

public interface ISessionRepository
{
    Task<SessionEntityDto> CreateAsync(SessionInternalDto dto);
    Task<SessionEntityDto?> GetByIdAsync(Guid id);
    Task<IEnumerable<SessionEntityDto>> ListAsync(int skip = 0, int take = 100);
    Task<bool> DeleteAsync(Guid id);
    Task<bool> UpdateAsync(Guid id, string newName, string? newCurrentGhostIdentity);
    // Update only the session-level system instructions (single source of truth for system prompts)
    Task<bool> UpdateSystemInstructionsAsync(Guid id, string? newSystemInstructions);

    // Update agent role (ghost identity), custom instructions, and composed system prompt atomically
    Task<bool> UpdateAgentRoleAsync(Guid id, string agentRole, string? customInstructions, string? newSystemInstructions);

    // Update custom instructions and composed system prompt atomically
    Task<bool> UpdateCustomInstructionsAsync(Guid id, string? customInstructions, string? composedPrompt);

    // Append a single message to the session in an append-only way.
    // Returns true if the append succeeded.
    Task<bool> AppendMessageAsync(Guid sessionId, ServerMessage serverMessage);

    // Soft-delete messages by marking them as archived (excluded from session loads).
    Task<int> ArchiveMessagesAsync(Guid sessionId, IEnumerable<Guid> messageIds);

    // Mark messages as compacted (excluded from session loads after context compaction).
    Task<int> CompactMessagesAsync(Guid sessionId, IEnumerable<Guid> messageIds);

    // Update the text of the first content part of a message.
    Task<bool> UpdateMessageTextAsync(Guid sessionId, Guid messageId, string newText);
}

// Small DTO used between controller and repo to avoid exposing EF types externally.
public sealed record SessionEntityDto(Guid Id, string? Name, DateTime CreatedUtc, DateTime? UpdatedUtc, SessionInternalDto SessionData);
