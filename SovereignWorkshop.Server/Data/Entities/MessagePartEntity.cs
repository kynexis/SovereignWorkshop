using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SovereignWorkshop.Server.Data.Entities;

[Table("MessageParts")]
public class MessagePartEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid MessageId { get; set; }

    // Simple text content; for binary attachments you can add DataUri or blob reference fields.
    public string? Text { get; set; }

    public string? DataUri { get; set; }

    public string? MediaType { get; set; }

    public string? AttachmentId { get; set; }

    // Order index for parts within a message (0-based)
    public int Ordinal { get; set; }

    public virtual MessageEntity? Message { get; set; }
}