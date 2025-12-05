namespace SovereignWorkshop.Core.Models.Librarian
{
    // Small, explicit shape used in ArchivalDecision.DetailsJson for lightweight provenance.
    public class DecisionDetails
    {
        public string DecidedBy { get; set; } = string.Empty; // e.g. "Layer1:Accept", "Layer2:Librarian"
        public string? Model { get; set; } // optional, for Layer2
        public double? MaxRelevance { get; set; } // optional, for Layer1 telemetry
        public DateTime? TimestampUtc { get; set; } = DateTime.UtcNow;
    }
}