namespace SovereignWorkshop.Core.Domain;

public class ArchivalResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public string? LibrarianResponse { get; set; }
    public string BookTitle { get; set; } = string.Empty;
    public int SectionsArchived { get; set; }
}
