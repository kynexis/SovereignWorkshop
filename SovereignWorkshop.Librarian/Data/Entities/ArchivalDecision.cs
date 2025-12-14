using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace SovereignWorkshop.Librarian.Data.Entities
{
    public class ArchivalDecision
    {
        [Key] public Guid Id { get; set; }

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
        
        // Typed column to record the Layer1 max relevance that triggered escalation/accept/reject.
        // Nullable so older rows without this value remain valid.
        public double? Layer1MaxRelevance { get; set; }

        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        
        public DateTime? UpdatedUtc { get; set; }

        // Optional link to the user/human reviewer id if you add that later
        public string? ReviewedBy { get; set; }
    }
}