using GlyphLedger.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Infrastructure.Persistence;

public class GlyphLedgerDbContext(DbContextOptions<GlyphLedgerDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<VirtualFolder> Folders => Set<VirtualFolder>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentPage> DocumentPages => Set<DocumentPage>();
    public DbSet<OcrLine> OcrLines => Set<OcrLine>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Username).IsRequired().HasMaxLength(40);
            entity.Property(e => e.Email).IsRequired().HasMaxLength(256);
            entity.Property(e => e.FirstName).HasMaxLength(100);
            entity.Property(e => e.LastName).HasMaxLength(100);
            entity.Property(e => e.PasswordHash).IsRequired().HasMaxLength(512);

            entity.HasIndex(e => e.Username).IsUnique();
            entity.HasIndex(e => e.Email).IsUnique();

            entity.HasMany(e => e.Folders)
                .WithOne(f => f.CreatedByUser)
                .HasForeignKey(f => f.CreatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(e => e.UploadedDocuments)
                .WithOne(d => d.UploadedByUser)
                .HasForeignKey(d => d.UploadedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(e => e.LockedDocuments)
                .WithOne(d => d.LockedByUser)
                .HasForeignKey(d => d.LockedByUserId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasMany(e => e.RefreshTokens)
                .WithOne(rt => rt.User)
                .HasForeignKey(rt => rt.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<VirtualFolder>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(80);
            entity.Property(e => e.Slug).IsRequired().HasMaxLength(100);
            entity.HasIndex(e => e.Slug).IsUnique();

            entity.HasMany(e => e.Documents)
                .WithOne(d => d.Folder)
                .HasForeignKey(d => d.FolderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Document>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.OriginalFileName).IsRequired().HasMaxLength(260);
            entity.Property(e => e.StoredFilePath).IsRequired().HasMaxLength(500);
            entity.Property(e => e.MimeType).IsRequired().HasMaxLength(100);
            entity.Property(e => e.LanguageHint).IsRequired().HasMaxLength(32);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(e => e.PredictedType).HasConversion<string>().HasMaxLength(32);
            entity.Property(e => e.ConfirmedType).HasConversion<string>().HasMaxLength(32);
            entity.Property(e => e.ModelVersion).IsRequired().HasMaxLength(64);
            entity.Property(e => e.ProbabilitiesJson).IsRequired();
            entity.Property(e => e.ExplainabilityJson).IsRequired();
            entity.Property(e => e.ExtractedFieldsJson).IsRequired();

            entity.HasIndex(e => new { e.FolderId, e.CreatedAtUtc });

            entity.HasMany(e => e.Pages)
                .WithOne(p => p.Document)
                .HasForeignKey(p => p.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.Lines)
                .WithOne(l => l.Document)
                .HasForeignKey(l => l.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DocumentPage>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ImageStoredPath).IsRequired().HasMaxLength(500);
            entity.Property(e => e.FaceBoxesJson).IsRequired();
            entity.HasIndex(e => new { e.DocumentId, e.PageNumber }).IsUnique();
        });

        modelBuilder.Entity<OcrLine>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Text).IsRequired();
            entity.HasIndex(e => new { e.DocumentId, e.PageNumber, e.LineIndex });
        });

        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.TokenHash).IsRequired().HasMaxLength(128);
            entity.HasIndex(e => e.TokenHash).IsUnique();
        });
    }
}
