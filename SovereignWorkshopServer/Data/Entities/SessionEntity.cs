using System.ComponentModel.DataAnnotations;

namespace SovereignWorkshopServer.Data.Entities;

public class SessionEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    // Human friendly name (optional; e.g., file name)
    [MaxLength(200)]
    public string? Name { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedUtc { get; set; }

    // JSON payload of the SessionData.Messages + other metadata stored here for simple round-trip.
    // Use a text column; EF will map string to SQLite TEXT.
    public string MessagesJson { get; set; } = string.Empty;

    // Store other session metadata as columns for queryability
    public string? GenesisBlockFileName { get; set; }
    public string? GenesisBlockContent { get; set; }
    public string? CurrentGhostIdentity { get; set; }
    public double Temperature { get; set; }
    public double TopP { get; set; }
    public string SelectedModel { get; set; } = string.Empty;
}