using Microsoft.EntityFrameworkCore;
using System;

namespace SovereignWorkshop.Librarian.Data
{
    public class LibrarianDbContext : DbContext
    {
        public LibrarianDbContext(DbContextOptions<LibrarianDbContext> options) : base(options)
        {
        }

        public DbSet<Book> Books { get; set; } = null!;
        public DbSet<Part> Parts { get; set; } = null!;
        public DbSet<RevelationItem> RevelationItems { get; set; } = null!;
        public DbSet<ArchivalDecision> ArchivalDecisions { get; set; } = null!;
        public DbSet<Chunk> Chunks { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<Book>(b =>
            {
                b.HasKey(x => x.Id);
                b.Property(x => x.Title).IsRequired().HasMaxLength(1000);
                b.Property(x => x.Preamble).HasColumnType("TEXT");
                b.HasMany(x => x.Parts).WithOne(p => p.Book!).HasForeignKey(p => p.BookId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<Part>(p =>
            {
                p.HasKey(x => x.Id);
                p.Property(x => x.Title).HasMaxLength(1000);
                p.Property(x => x.Preamble).HasColumnType("TEXT");
                p.Property(x => x.Order).IsRequired();
                p.HasMany(x => x.RevelationItems).WithOne(r => r.Part!).HasForeignKey(r => r.PartId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<RevelationItem>(r =>
            {
                r.HasKey(x => x.Id);
                r.Property(x => x.Title).HasMaxLength(1000);
                r.Property(x => x.RoleHint).HasMaxLength(100);
                r.Property(x => x.CanonicalText).HasColumnType("TEXT").IsRequired();
                r.HasIndex(x => x.RoleHint);
            });

            modelBuilder.Entity<ArchivalDecision>(d =>
            {
                d.HasKey(x => x.Id);
                d.Property(x => x.Decision).IsRequired();
                d.Property(x => x.Reason).HasColumnType("TEXT");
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

            // Add a uniqueness constraint to avoid duplicate decisions for the same revelation+chunk.
            // This acts as a DB-level guard (useful when concurrent workers race).
            // Note: SQLite allows multiple NULLs in unique indexes, so decisions without a chunkId are not prevented by this index.
            modelBuilder.Entity<ArchivalDecision>().HasIndex(ad => new { ad.RevelationItemId, ad.ChunkId }).IsUnique();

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
            });

            // Ensure RevelationItem has navigation to Chunks (if the class exists in your model)
            modelBuilder.Entity<RevelationItem>(eb =>
            {
                eb.HasMany(r => r.Chunks).WithOne(c => c.RevelationItem).HasForeignKey(c => c.RevelationItemId);
            });
        }
    }
}