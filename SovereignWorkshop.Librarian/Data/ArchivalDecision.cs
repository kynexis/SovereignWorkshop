using System;
using System.ComponentModel.DataAnnotations;

namespace SovereignWorkshop.Librarian.Data
{
    public class ArchivalDecision
    {
        [Key] public Guid Id { get; set; }

        // The chunk this decision primarily concerns (nullable if decision is broader)
        public Guid? ChunkId { get; set; }

        // The revelation item (optional)
        public Guid? RevelationItemId { get; set; }

        // Navigation back to the related RevelationItem (optional but required by Fluent config)
        public RevelationItem? RevelationItem { get; set; }
        
        public ICollection<Chunk>? Chunks { get; set; } = new List<Chunk>();

        // Decision enum as string: "Accepted", "Rejected", "Ambiguous", "Merged"
        [MaxLength(64)] public string Decision { get; set; } = "Ambiguous";

        // Short reason for quick diagnostics
        public string? Reason { get; set; }

        // Extra details, possibly JSON with scores, neighbours etc.
        public string? DetailsJson { get; set; }

        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        // Optional link to the user/human reviewer id if you add that later
        public string? ReviewedBy { get; set; }
    }
}