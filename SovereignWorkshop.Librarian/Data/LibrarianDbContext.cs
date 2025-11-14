using Microsoft.EntityFrameworkCore;
using System;

namespace SovereignWorkshop.Librarian.Data
{
    public class LibrarianDbContext : DbContext
    {
        public LibrarianDbContext(DbContextOptions<LibrarianDbContext> options) : base(options) { }

        public DbSet<Book> Books { get; set; } = null!;
        public DbSet<Part> Parts { get; set; } = null!;
        public DbSet<RevelationItem> RevelationItems { get; set; } = null!;
        public DbSet<ArchivalDecision> ArchivalDecisions { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<Book>(b =>
            {
                b.HasKey(x => x.Id);
                b.Property(x => x.Title).IsRequired().HasMaxLength(1000);
                b.Property(x => x.Preamble).HasColumnType("TEXT");
                b.HasMany(x => x.Parts).WithOne(p => p.Book!).HasForeignKey(p => p.BookId).OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<Part>(p =>
            {
                p.HasKey(x => x.Id);
                p.Property(x => x.Title).HasMaxLength(1000);
                p.Property(x => x.Order).IsRequired();
                p.HasMany(x => x.RevelationItems).WithOne(r => r.Part!).HasForeignKey(r => r.PartId).OnDelete(DeleteBehavior.Cascade);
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
                d.HasOne(x => x.RevelationItem).WithMany(r => r.Decisions).HasForeignKey(x => x.RevelationItemId).OnDelete(DeleteBehavior.Cascade);
            });
        }
    }

    public class Book
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Title { get; set; } = string.Empty;
        public string? Preamble { get; set; }
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        public virtual ICollection<Part> Parts { get; set; } = new List<Part>();
    }

    public class Part
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid BookId { get; set; }
        public Book? Book { get; set; }

        public string Title { get; set; } = string.Empty;
        public int Order { get; set; }
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        public virtual ICollection<RevelationItem> RevelationItems { get; set; } = new List<RevelationItem>();
    }

    public class RevelationItem
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid PartId { get; set; }
        public Part? Part { get; set; }

        // Short title or heading (if available; otherwise a generated label)
        public string? Title { get; set; }
        // Role hint such as "artifact", "revelation", "doctrine", "unknown"
        public string? RoleHint { get; set; }
        // Canonical, full text of the item
        public string CanonicalText { get; set; } = string.Empty;
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        public virtual ICollection<ArchivalDecision> Decisions { get; set; } = new List<ArchivalDecision>();
    }

    public class ArchivalDecision
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid RevelationItemId { get; set; }
        public RevelationItem? RevelationItem { get; set; }

        // "Accepted", "Rejected", "Pending"
        public string Decision { get; set; } = string.Empty;
        // Short explanation or Rule/LRS
        public string? Reason { get; set; }
        public double? Confidence { get; set; }
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    }
}