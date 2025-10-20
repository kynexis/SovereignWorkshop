using Microsoft.EntityFrameworkCore;
using WorkshopLibrary.Shared.Models;
using SovereignWorkshopServer.Data.Entities;
using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : DbContext(options)
{
    // Entities — keep these in-sync with the DTOs / repository mapping
    public DbSet<GhostChatMessageDto> Messages { get; set; } = null!;
    public DbSet<ChatMessageContentPartDto> MessageParts { get; set; } = null!;

    // --- Attachments & Sessions ---
    public DbSet<AttachmentEntity> Attachments { get; set; } = null!;
    public DbSet<SessionEntity> Sessions { get; set; } = null!;

    // --- Archive tables ---
    public DbSet<ArchiveVolume> ArchiveVolumes { get; set; } = null!;
    public DbSet<ArchiveLine> ArchiveLines { get; set; } = null!;
    public DbSet<RollingSummary> RollingSummaries { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Map the message -> parts relationship if you want to persist parts as owned/child entities.
        // Example: store parts as a separate table with MessageId FK (simple demonstration).
        modelBuilder.Entity<GhostChatMessageDto>(b =>
        {
            b.HasKey(m => m.Id);
            b.Property(m => m.SemanticRole).HasMaxLength(64).IsRequired();
            b.Property(m => m.CreatedUtc).IsRequired();
            // If you prefer to normalize parts into a separate table, configure here.
        });

        modelBuilder.Entity<ChatMessageContentPartDto>(b =>
        {
            b.HasKey(p => p.Text); // placeholder: adjust to real PK if you add an Id
            // NOTE: You will likely want a proper primary key and a MessageId FK in a real schema.
        });
        
        // --- Archive tables ---
        modelBuilder.Entity<ArchiveVolume>(b =>
        {
            b.HasKey(v => v.Id);
            b.Property(v => v.ConversationId).HasMaxLength(200);
            b.Property(v => v.CreatedUtc).IsRequired();
            b.HasMany(v => v.Lines).WithOne(l => l.Volume).HasForeignKey(l => l.VolumeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ArchiveLine>(b =>
        {
            b.HasKey(l => l.Id);
            b.Property(l => l.JsonLine).IsRequired();
            b.Property(l => l.Sequence).IsRequired();
            b.HasIndex(l => new { l.VolumeId, l.Sequence }).IsUnique();
            b.Property(l => l.CreatedUtc).IsRequired();
        });

        modelBuilder.Entity<RollingSummary>(b =>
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
            b.Property(s => s.MessagesJson).IsRequired();
            b.Property(s => s.CreatedUtc).IsRequired();
            b.HasIndex(s => s.CreatedUtc);
        });

        // --- Attachment configuration ---
        modelBuilder.Entity<AttachmentEntity>(b =>
        {
            b.HasKey(a => a.Id);
            b.Property(a => a.FileName).IsRequired();
            b.Property(a => a.RelativePath).IsRequired();
            b.Property(a => a.UploadedUtc).IsRequired();
        });
    }
}
