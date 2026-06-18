using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Models.Domain;

namespace SovereignWorkshop.Core.Interfaces;

public class CommandContext
{
    public string SessionId { get; init; } = string.Empty;
    public string ConnectionId { get; init; } = string.Empty;
    public Guid? SessionUuid { get; init; }
    public ActiveBlueprintState? Blueprint { get; init; }
    public string? RawArguments { get; set; }
    public IEnumerable<ServerMessage>? RecentMessages { get; init; }
}
