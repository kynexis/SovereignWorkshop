namespace SovereignWorkshopServer.Repositories;

public sealed record SessionDataDto
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string? Name { get; init; }
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public DateTime? UpdatedUtc { get; init; }
    public WorkshopLibrary.Shared.Models.SessionData SessionData { get; init; } = new();
}
