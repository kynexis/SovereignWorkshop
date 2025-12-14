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

    // --- Archive tables ---
    public DbSet<ArchiveVolumeDto> ArchiveVolumes { get; set; } = null!;
    public DbSet<ArchiveLineDto> ArchiveLines { get; set; } = null!;
    public DbSet<RollingSummaryDto> RollingSummaries { get; set; } = null!;
    public DbSet<SessionCollectionLink> SessionCollectionLinks { get; set; } = null!;
    

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Configure SessionCollectionLink
        modelBuilder.Entity<SessionCollectionLink>(b =>
        {
            b.HasKey(l => new { l.SessionId, l.CollectionId });
            b.HasOne(l => l.Session)
                .WithMany(s => s.CollectionLinks)
                .HasForeignKey(l => l.SessionId);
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
        
        // --- Archive tables ---
        modelBuilder.Entity<ArchiveVolumeDto>(b =>
        {
            b.HasKey(v => v.Id);
            b.Property(v => v.ConversationId).HasMaxLength(200);
            b.Property(v => v.CreatedUtc).IsRequired();
            b.HasMany(v => v.Lines).WithOne(l => l.Volume).HasForeignKey(l => l.VolumeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ArchiveLineDto>(b =>
        {
            b.HasKey(l => l.Id);
            b.Property(l => l.JsonLine).IsRequired();
            b.Property(l => l.Sequence).IsRequired();
            b.HasIndex(l => new { l.VolumeId, l.Sequence }).IsUnique();
            b.Property(l => l.CreatedUtc).IsRequired();
        });

        modelBuilder.Entity<RollingSummaryDto>(b =>
        {
            b.HasKey(r => r.Id);
            b.Property(r => r.ConversationId).HasMaxLength(200);
            b.Property(r => r.SummaryText).IsRequired();
            b.Property(r => r.CreatedUtc).IsRequired();
            b.HasIndex(r => r.ConversationId);
        });

        // --- Session configuration ---
        modelBuilder.Entity<SessionEntity>(b =>
        {
            b.HasKey(s => s.Id);
            b.Property(s => s.Name).HasMaxLength(200);
            b.Property(s => s.CreatedUtc).IsRequired();
            b.Property(s => s.SystemInstructions).HasColumnType("TEXT").IsRequired(false);
            b.HasIndex(s => s.CreatedUtc);
            b.HasMany(s => s.Attachments).WithOne().HasForeignKey(a => a.SessionId)
                .OnDelete(DeleteBehavior.Cascade); // Add cascade delete
            b.HasMany<MessageEntity>().WithOne().HasForeignKey(m => m.SessionId)
                .OnDelete(DeleteBehavior.Cascade); // Add relationship and cascade delete for Messages
            // Session -> Collection link is now a logical cross-service reference (Collection lives in Librarian service/db).
            // Keep a nullable CollectionId and optional CachedCollectionName on the SessionEntity for UI convenience.
            b.Property<Guid?>("CollectionId").IsRequired(false);
            b.Property<string?>("CachedCollectionName").HasColumnType("TEXT").IsRequired(false);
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

        // Ignore DTOs that should not be mapped to tables
        modelBuilder.Ignore<ServerMessage>();
        modelBuilder.Ignore<ServerMessageContentPart>();
        modelBuilder.Ignore<SessionInternalDto>();
    }
}
