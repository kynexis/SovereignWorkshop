namespace SovereignWorkshop.Core.Models.Librarian;

public class GenesisBookDto
{
    public string BookTitle { get; set; } = "Untitled Book";
    public string? BookPreamble { get; set; }

    // Optional hint: which Collection (by Id) this Book belongs to in the Librarian DB.
    // If provided, ingestion will attempt to use that CollectionEntity when creating the Book.
    public Guid? CollectionId { get; set; }
    public List<GenesisPartDto> Parts { get; set; } = new();
}