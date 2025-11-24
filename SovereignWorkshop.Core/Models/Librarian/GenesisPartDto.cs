namespace SovereignWorkshop.Core.Models.Librarian;

public class GenesisPartDto
{
    public string PartTitle { get; set; } = "Untitled Part";
    public string? PartPreamble { get; set; }
    public List<GenesisSectionDto> Sections { get; set; } = new();
}