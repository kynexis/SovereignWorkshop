namespace SovereignWorkshop.Core.Models.Librarian;

public class GenesisBookDto
{
    public string BookTitle { get; set; } = "Untitled Book";
    public string? BookPreamble { get; set; }
    public List<GenesisPartDto> Parts { get; set; } = new();
}