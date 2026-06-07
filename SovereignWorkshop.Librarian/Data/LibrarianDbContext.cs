using Microsoft.EntityFrameworkCore;
using System;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Librarian.Data.Entities;

namespace SovereignWorkshop.Librarian.Data
{
    public class LibrarianDbContext : DbContext
    {
        public LibrarianDbContext(DbContextOptions<LibrarianDbContext> options) : base(options)
        {
        }
    
        public DbSet<Entities.Collection> Collections { get; set; } = null!;
        public DbSet<Book> Books { get; set; } = null!;
        public DbSet<Part> Parts { get; set; } = null!;
        public DbSet<RevelationItem> RevelationItems { get; set; } = null!;
        public DbSet<ArchivalDecision> ArchivalDecisions { get; set; } = null!;
        public DbSet<Chunk> Chunks { get; set; } = null!;
        
        public DbSet<ArchiveVolumeDto> ArchiveVolumes { get; set; } = null!;
        public DbSet<ArchiveLineDto> ArchiveLines { get; set; } = null!;
        public DbSet<SessionSummary> SessionSummaries { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            
            // Archive volumes and lines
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
                b.Property(l => l.ServerMessageId).IsRequired(false);
                b.HasIndex(l => l.ServerMessageId);
            });

            // SessionSummaries
            modelBuilder.Entity<SessionSummary>(ss =>
            {
                ss.HasKey(x => x.Id);
                ss.Property(x => x.SessionId).IsRequired();
                ss.Property(x => x.Content).IsRequired();
                ss.Property(x => x.CreatedUtc).IsRequired();
                ss.HasIndex(x => x.SessionId);
            });

            // Collections
            modelBuilder.Entity<Collection>(c =>
            {
                c.HasKey(x => x.Id);
                c.Property(x => x.CollectionName).IsRequired();
                c.Property(x => x.ExternalCollectionId).HasColumnType("TEXT").IsRequired(false);
                c.Property(x => x.ConfigurationJson).HasColumnType("TEXT").IsRequired(false);
                c.Property(x => x.Dimension).IsRequired(false);
                c.Property(x => x.ImportedUtc).IsRequired();
                c.Property(x => x.UpdatedUtc).IsRequired();
                c.HasIndex(x => x.CollectionName);
                c.HasIndex(x => x.ExternalCollectionId).IsUnique(false);

                // Map concrete BookCount/ChunkCount properties (optional ints on the entity).
                // Use INTEGER default so DB migrations create a non-null default if needed.
                c.Property<int?>(x => x.BookCount).HasDefaultValue(0).HasColumnType("INTEGER").IsRequired(false);
                c.Property<int?>(x => x.ChunkCount).HasDefaultValue(0).HasColumnType("INTEGER").IsRequired(false);
                // Index the counts to make admin queries faster
                c.HasIndex(x => x.BookCount);
                c.HasIndex(x => x.ChunkCount);
            });

            // Books
            modelBuilder.Entity<Book>(b =>
            {
                b.HasKey(x => x.Id);
                b.Property(x => x.Title).IsRequired().HasMaxLength(1000);
                b.Property(x => x.Preamble).HasColumnType("TEXT");

                // Books belong optionally to a CollectionEntity. When a Collection is deleted we choose Cascade
                // or SetNull depending on semantics; use SetNull here to avoid deleting Books accidentally.
                b.HasOne(x => x.Collection)
                    .WithMany(c => c.Books)
                    .HasForeignKey(x => x.CollectionEntityId)
                    .OnDelete(DeleteBehavior.SetNull);

                b.HasMany(x => x.Parts).WithOne(p => p.Book!).HasForeignKey(p => p.BookId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // Parts
            modelBuilder.Entity<Part>(p =>
            {
                p.HasKey(x => x.Id);
                p.Property(x => x.Title).HasMaxLength(1000);
                p.Property(x => x.Preamble).HasColumnType("TEXT");
                p.Property(x => x.Order).IsRequired();
                p.HasMany(x => x.RevelationItems).WithOne(r => r.Part!).HasForeignKey(r => r.PartId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // RevelationItems
            modelBuilder.Entity<RevelationItem>(r =>
            {
                r.HasKey(x => x.Id);
                r.Property(x => x.Title).HasMaxLength(1000);
                r.Property(x => x.RoleHint).HasMaxLength(100);
                r.Property(x => x.CanonicalText).HasColumnType("TEXT").IsRequired();
                r.HasIndex(x => x.RoleHint);
            });

            // ArchivalDecisions
            modelBuilder.Entity<ArchivalDecision>(d =>
            {
                d.HasKey(x => x.Id);
                d.Property(x => x.Decision).IsRequired();
                d.Property(x => x.Reason).HasColumnType("TEXT");
                d.Property(x => x.UpdatedUtc).IsRequired(false).HasColumnType("TEXT");
                d.HasOne(x => x.RevelationItem)
                    .WithMany(r => r.Decisions)
                    .HasForeignKey(x => x.RevelationItemId)
                    .OnDelete(DeleteBehavior.Cascade);

                // Configure ArchivalDecision -> Chunks relationship (use existing Chunk.ArchivalDecisionId)
                d.HasMany(x => x.Chunks)
                    .WithOne(c => c.ArchivalDecision)
                    .HasForeignKey(c => c.ArchivalDecisionId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            // Ensure the typed Layer1MaxRelevance column is mapped (nullable double)
            modelBuilder.Entity<ArchivalDecision>(eb =>
            {
                eb.Property(d => d.Layer1MaxRelevance).IsRequired(false);
                eb.HasIndex(d => d.Layer1MaxRelevance).HasDatabaseName("IX_ArchivalDecision_Layer1MaxRelevance");
            });

            modelBuilder.Entity<Chunk>(eb =>
            {
                eb.HasKey(c => c.Id);
                eb.HasOne(c => c.RevelationItem)
                    .WithMany(r => r.Chunks)
                    .HasForeignKey(c => c.RevelationItemId)
                    .OnDelete(DeleteBehavior.SetNull);

                eb.HasOne(c => c.Part)
                    .WithMany()
                    .HasForeignKey(c => c.PartId)
                    .OnDelete(DeleteBehavior.SetNull);

                eb.HasOne(c => c.Book)
                    .WithMany()
                    .HasForeignKey(c => c.BookId)
                    .OnDelete(DeleteBehavior.SetNull);
            });


            modelBuilder.Entity<ArchivalDecision>(eb =>
            {
                eb.HasKey(d => d.Id);
                eb.Property(d => d.Decision).HasMaxLength(64);
                eb.Property(d => d.UpdatedUtc).IsRequired(false);
            });

            // Ensure RevelationItem has navigation to Chunks (if the class exists in your model)
            modelBuilder.Entity<RevelationItem>(eb =>
            {
                eb.HasMany(r => r.Chunks).WithOne(c => c.RevelationItem).HasForeignKey(c => c.RevelationItemId);
            });
        }
    }
}