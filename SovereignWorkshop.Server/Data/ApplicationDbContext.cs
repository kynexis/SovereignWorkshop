using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Server.Data.Entities;
using SovereignWorkshop.Server.Models;

namespace SovereignWorkshop.Server.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : DbContext(options)
{
    // Entities — keep these in-sync with the DTOs / repository mapping
    // Append-only messages and message parts
    public DbSet<MessageEntity> Messages { get; set; } = null!;
    public DbSet<MessagePartEntity> MessageParts { get; set; } = null!;

    // --- Attachments & Sessions ---
    public DbSet<AttachmentEntity> Attachments { get; set; } = null!;
    public DbSet<SessionEntity> Sessions { get; set; } = null!;
    public DbSet<SessionCollectionLink> SessionCollectionLinks { get; set; } = null!;
    public DbSet<TaskEntity> Tasks { get; set; } = null!;
    

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Configure SessionCollectionLink
        modelBuilder.Entity<SessionCollectionLink>(b =>
        {
            b.HasKey(l => new { l.SessionId, l.CollectionId });
            b.Property(l => l.CollectionName).IsRequired().HasMaxLength(200);
            b.HasOne(l => l.Session)
                .WithMany(s => s.CollectionLinks)
                .HasForeignKey(l => l.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure MessageEntity
        modelBuilder.Entity<MessageEntity>(b =>
        {
            b.HasKey(m => m.Id);
            b.Property(m => m.SemanticRole).IsRequired();
            b.Property(m => m.CreatedUtc).IsRequired();

            // Add an index on ClientMessageId to speed up lookups / dedup by client correlation id.
            b.HasIndex(m => m.ClientMessageId).HasDatabaseName("IX_Messages_ClientMessageId");

            // Messages are stored in a normalized schema:
            // - Messages table contains one row per message (MessageEntity)
            // - MessageParts table contains the ordered text/data parts for each message (MessagePartEntity)
            //
            // The repository (EfSessionRepository) reads/writes messages and parts using these tables.
            // The previous comments suggesting "store parts as a separate table (simple demonstration)"
            // are now implemented concretely above; no placeholder or temporary schema remains.
            //
            // Keep the explicit mapping here minimal: EF relationships for MessageEntity -> MessagePartEntity
            // are expressed via the MessagePartEntity.Parts collection and foreign key on MessagePartEntity.MessageId.
        });

        modelBuilder.Entity<MessagePartEntity>(b =>
        {
            b.HasKey(p => p.Id);
            b.Property(p => p.MessageId).IsRequired();
            b.Property(p => p.Ordinal).IsRequired();
            // Text/DataUri/MediaType are optional depending on content type
            b.Property(p => p.Text).HasColumnType("TEXT");
            b.Property(p => p.DataUri).HasColumnType("TEXT");
            b.Property(p => p.MediaType).HasColumnType("TEXT");
            b.Property(p => p.AttachmentId).HasColumnType("TEXT"); // Map AttachmentId
            b.HasOne(p => p.Message).WithMany(m => m.Parts).HasForeignKey(p => p.MessageId);
            b.HasOne<AttachmentEntity>().WithMany().HasForeignKey(p => p.AttachmentId); // Relationship to AttachmentEntity
        });

        // --- Session configuration ---
        modelBuilder.Entity<SessionEntity>(b =>
        {
            b.HasKey(s => s.Id);
            b.Property(s => s.Name).HasMaxLength(200);
            b.Property(s => s.CreatedUtc).IsRequired();
            b.Property(s => s.SystemInstructions).HasColumnType("TEXT").IsRequired(false);
            b.Property(s => s.CustomInstructions).HasColumnType("TEXT").IsRequired(false);
            b.HasIndex(s => s.CreatedUtc);
            b.HasMany(s => s.Attachments).WithOne().HasForeignKey(a => a.SessionId)
                .OnDelete(DeleteBehavior.Cascade); // Add cascade delete
            b.HasMany<MessageEntity>().WithOne().HasForeignKey(m => m.SessionId)
                .OnDelete(DeleteBehavior.Cascade); // Add relationship and cascade delete for Messages
            // Collection links are managed via SessionCollectionLink (multi-collection support).
        });

        // --- Attachment configuration ---
        modelBuilder.Entity<AttachmentEntity>(b =>
        {
            b.HasKey(a => a.Id);
            b.Property(a => a.FileName).IsRequired();
            b.Property(a => a.RelativePath).IsRequired();
            b.Property(a => a.UploadedUtc).IsRequired();
            b.Property(a => a.SessionId).IsRequired(false);
            b.Property(a => a.Description).HasColumnType("TEXT").IsRequired(false);
            // RemoteUrl is optional: it will be populated when the attachment is uploaded to the Illuminator (System B).
            // Store as TEXT and allow nulls.
            b.Property(a => a.RemoteUrl).HasColumnType("TEXT").IsRequired(false);
        });

        // --- Task configuration ---
        modelBuilder.Entity<TaskEntity>(b =>
        {
            b.HasKey(t => t.Id);
            b.Property(t => t.Title).IsRequired().HasMaxLength(500);
            b.Property(t => t.Status).IsRequired().HasMaxLength(20);
            b.Property(t => t.Priority).IsRequired().HasMaxLength(10);
            b.Property(t => t.CreatedUtc).IsRequired();
            b.Property(t => t.ProjectName).HasMaxLength(200).IsRequired(false);
            b.Property(t => t.Assignee).HasMaxLength(100).IsRequired(false);
            b.Property(t => t.Description).HasColumnType("TEXT").IsRequired(false);
            b.Property(t => t.Labels).HasColumnType("TEXT").IsRequired(false);
            b.HasIndex(t => new { t.Status, t.Order }).HasDatabaseName("IX_Tasks_Status_Order");
        });

        // Ignore DTOs that should not be mapped to tables
        modelBuilder.Ignore<ServerMessage>();
        modelBuilder.Ignore<ServerMessageContentPart>();
        modelBuilder.Ignore<SessionInternalDto>();
    }
}
