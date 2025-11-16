using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SovereignWorkshop.Librarian.Data
{
    public class Chunk
    {
        [Key]
        public Guid Id { get; set; }

        // Optional FK linking back to the canonical RevelationItem
        public Guid? RevelationItemId { get; set; }
        public RevelationItem? RevelationItem { get; set; }

        // Optional parent links for convenient queries
        public Guid? PartId { get; set; }
        public Part? Part { get; set; }

        public Guid? BookId { get; set; }
        public Book? Book { get; set; }

        // Friendly collection name (e.g. "Genesis Document")
        [MaxLength(256)]
        public string? CollectionName { get; set; }

        // Example values: "Revelation", "Artifact", "PartSummary", "BookPreamble"
        [MaxLength(64)]
        public string? ChunkType { get; set; }

        // Order inside parent
        public int SequenceInParent { get; set; } = 0;

        // Canonical chunk text
        public string Text { get; set; } = string.Empty;

        // A short/title for the chunk, useful for debugging/ranking results
        [MaxLength(256)]
        public string? Title { get; set; }

        // Content hash for dedup checks (e.g. "sha256:abcd...")
        [MaxLength(128)]
        public string? SourceHash { get; set; }

        // Version number for re-chunk/editing
        public int Version { get; set; } = 1;

        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

        // Optional Archive decision FK
        public Guid? ArchivalDecisionId { get; set; }
        public ArchivalDecision? ArchivalDecision { get; set; }
    }
}