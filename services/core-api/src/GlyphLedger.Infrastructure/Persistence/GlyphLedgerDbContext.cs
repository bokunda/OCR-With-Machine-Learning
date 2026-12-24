using GlyphLedger.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Infrastructure.Persistence;

/// <summary>
/// The application's data model. Column types differ per database, so each provider has its own subclass with its own migrations.
/// </summary>
public abstract class GlyphLedgerDbContext(DbContextOptions options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<VirtualFolder> Folders => Set<VirtualFolder>();
    public DbSet<FolderMember> FolderMembers => Set<FolderMember>();
    public DbSet<CustomField> CustomFields => Set<CustomField>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentPage> DocumentPages => Set<DocumentPage>();
    public DbSet<OcrLine> OcrLines => Set<OcrLine>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<Webhook> Webhooks => Set<Webhook>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        UpdateSearchText();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        UpdateSearchText();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void UpdateSearchText()
    {
        foreach (var entry in ChangeTracker.Entries<OcrLine>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Entity.SearchText = SearchNormalizer.Normalize(entry.Entity.Text);
            }
        }
    }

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
                .OnDelete(DeleteBehavior.SetNull);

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
            entity.HasIndex(e => new { e.CreatedByUserId, e.Slug }).IsUnique();

            entity.HasMany(e => e.Documents)
                .WithOne(d => d.Folder)
                .HasForeignKey(d => d.FolderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FolderMember>(entity =>
        {
            entity.HasKey(e => new { e.FolderId, e.UserId });
            entity.HasIndex(e => e.UserId);
            entity.HasOne(e => e.Folder)
                .WithMany(f => f.Members)
                .HasForeignKey(e => e.FolderId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApiKey>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(60);
            entity.Property(e => e.Prefix).IsRequired().HasMaxLength(16);
            entity.Property(e => e.KeyHash).IsRequired().HasMaxLength(64);
            entity.HasIndex(e => e.KeyHash).IsUnique();
            entity.HasIndex(e => e.UserId);
            entity.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Webhook>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Url).IsRequired().HasMaxLength(500);
            entity.Property(e => e.Secret).IsRequired().HasMaxLength(100);
            entity.HasIndex(e => e.UserId);
            entity.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WebhookDelivery>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Event).IsRequired().HasMaxLength(40);
            entity.Property(e => e.Payload).IsRequired().HasMaxLength(500);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(e => e.Error).HasMaxLength(40);
            entity.HasIndex(e => new { e.WebhookId, e.CreatedAtUtc });
            entity.HasIndex(e => new { e.Status, e.NextAttemptAtUtc });
            entity.HasOne(e => e.Webhook)
                .WithMany(w => w.Deliveries)
                .HasForeignKey(e => e.WebhookId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CustomField>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(60);
            entity.Property(e => e.Labels).IsRequired().HasMaxLength(1000);
            entity.Property(e => e.Type).HasConversion<string>().HasMaxLength(20);
            entity.HasIndex(e => e.FolderId);
            entity.HasOne(e => e.Folder)
                .WithMany(f => f.CustomFields)
                .HasForeignKey(e => e.FolderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Document>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.OriginalFileName).IsRequired().HasMaxLength(260);
            entity.Property(e => e.StoredFilePath).IsRequired().HasMaxLength(500);
            entity.Property(e => e.MimeType).IsRequired().HasMaxLength(100);
            entity.Property(e => e.ContentHash).HasMaxLength(64);
            entity.Property(e => e.LanguageHint).IsRequired().HasMaxLength(32);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(e => e.PredictedType).HasConversion<string>().HasMaxLength(32);
            entity.Property(e => e.ConfirmedType).HasConversion<string>().HasMaxLength(32);
            entity.Property(e => e.ModelVersion).IsRequired().HasMaxLength(64);
            entity.Property(e => e.ProbabilitiesJson).IsRequired();
            entity.Property(e => e.ExplainabilityJson).IsRequired();
            entity.Property(e => e.ExtractedFieldsJson).IsRequired();
            entity.Property(e => e.CodesJson).IsRequired().HasDefaultValue("[]");
            entity.Property(e => e.FieldCorrectionsJson).IsRequired().HasDefaultValue("{}");

            entity.HasIndex(e => new { e.FolderId, e.CreatedAtUtc });
            entity.HasIndex(e => e.ContentHash);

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
            entity.Property(e => e.TablesJson).IsRequired().HasDefaultValue("[]");
            entity.Property(e => e.FaceBoxesJson).IsRequired();
            entity.HasIndex(e => new { e.DocumentId, e.PageNumber }).IsUnique();
        });

        modelBuilder.Entity<OcrLine>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Text).IsRequired();
            entity.Property(e => e.OriginalText).IsRequired();
            entity.Property(e => e.SearchText).IsRequired();
            entity.HasIndex(e => new { e.IsReviewed, e.Confidence });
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
