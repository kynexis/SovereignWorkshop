namespace SovereignWorkshop.Librarian.Data;

public class Book
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public string? Preamble { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public virtual ICollection<Part> Parts { get; set; } = new List<Part>();
}