using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SovereignWorkshop.Server.Data.Entities;

// Append-only messages table.
// Each message belongs to a session (SessionId foreign key) and has zero-or-more parts (MessageParts).
[Table("Messages")]
public class MessageEntity
{
    [Key]
    public Guid Id { get; set; }

    // The session_conversation id this message belongs to
    public Guid SessionId { get; set; }

    public string SemanticRole { get; set; } = string.Empty;

    public string? GhostIdentity { get; set; }

    public bool IsTransient { get; set; }

    public bool DoNotSummarize { get; set; }

    public bool IsForModel { get; set; }

    public bool IsArchived { get; set; }

    public bool IsCompacted { get; set; }

    public string? ClientMessageId { get; set; }

    // CreatedUtc stored in UTC
    public DateTime CreatedUtc { get; set; }

    public DateTime? UpdatedUtc { get; set; }

    // Optional JSON metadata (if needed)
    public string? MetadataJson { get; set; }

    // Navigation to parts
    public virtual ICollection<MessagePartEntity> Parts { get; set; } = new List<MessagePartEntity>();

    // Ensure each new entity gets a unique Id by default
    public MessageEntity()
    {
        if (Id == Guid.Empty)
        {
            Id = Guid.NewGuid();
        }
    }
}