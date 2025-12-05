namespace SovereignWorkshop.Core.Models.Librarian;

// Lightweight DTO describing a Librarian collection (matches the Librarian /collections response).
public sealed record CollectionInfoDto
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? ExternalCollectionId { get; init; }
    public int? Dimension { get; init; }
}
