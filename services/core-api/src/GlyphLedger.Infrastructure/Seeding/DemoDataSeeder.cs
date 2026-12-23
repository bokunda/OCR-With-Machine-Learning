using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Documents;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GlyphLedger.Infrastructure.Seeding;

/// <summary>
/// Creates the shared demo account with its sample documents on first startup, and can put it back to that state.
/// </summary>
public sealed class DemoDataSeeder(
    GlyphLedgerDbContext db,
    IPasswordHasher<User> passwordHasher,
    IFileStorageService fileStorage,
    IAiEngineClient aiClient,
    IConfiguration configuration,
    IHostEnvironment environment,
    DocumentProcessingQueue processingQueue,
    ILogger<DemoDataSeeder> logger)
{
    private const string DemoUsername = "demo";
    private const string SampleFolderSlug = "sample-documents";

    private static readonly (string FileName, string LanguageHint)[] SampleFiles =
    [
        ("id-driver-license.png", "auto"),
        ("form-application.jpg", "auto"),
        ("doc-article.jpg", "auto"),
        ("doc-serbian-enzynorm.png", "srp")
    ];

    /// <summary>Its password is public, so nobody may change or delete it for everyone else.</summary>
    public static bool IsDemoAccount(User user) =>
        string.Equals(user.Username, DemoUsername, StringComparison.OrdinalIgnoreCase);

    public async Task SeedAsync(CancellationToken ct)
    {
        var rawEnabled = configuration["DemoSeed:Enabled"];
        var enabled = string.IsNullOrWhiteSpace(rawEnabled) || !bool.TryParse(rawEnabled, out var parsed) || parsed;
        if (!enabled)
        {
            return;
        }

        if (await db.Users.AnyAsync(ct))
        {
            return;
        }

        var now = DateTime.UtcNow;
        var demoUser = new User
        {
            Id = Guid.NewGuid(),
            Username = DemoUsername,
            Email = "demo@glyphledger.local",
            FirstName = "Demo",
            LastName = "Reviewer",
            CreatedAtUtc = now
        };
        demoUser.PasswordHash = passwordHasher.HashPassword(demoUser, "Demo1234!");

        db.Users.Add(demoUser);
        await AddSampleFolderAsync(demoUser, ct);
    }

    /// <summary>
    /// Deletes everything visitors left in the demo account, including what they taught the model, and starts it over.
    /// The age of the sample folder tells when that last happened, so restarts do not postpone it.
    /// </summary>
    public async Task ResetIfOlderThanAsync(TimeSpan maxAge, CancellationToken ct)
    {
        var demoUser = await db.Users.SingleOrDefaultAsync(u => u.Username == DemoUsername, ct);
        if (demoUser is null)
        {
            return;
        }

        var cutoff = DateTime.UtcNow - maxAge;
        if (await db.Folders.AnyAsync(
            f => f.CreatedByUserId == demoUser.Id && f.Slug == SampleFolderSlug && f.CreatedAtUtc > cutoff, ct))
        {
            return;
        }

        try
        {
            await aiClient.RemoveActiveLearningSamplesAsync(demoUser.Id.ToString(), ct);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "The demo reset is postponed because the AI engine is unavailable.");
            return;
        }

        var folders = await db.Folders
            .Where(f => f.CreatedByUserId == demoUser.Id)
            .Include(f => f.Documents)
            .ThenInclude(d => d.Pages)
            .ToListAsync(ct);
        db.Folders.RemoveRange(folders);
        await db.SaveChangesAsync(ct);

        foreach (var doc in folders.SelectMany(f => f.Documents))
        {
            try
            {
                await fileStorage.DeleteDocumentFilesAsync(
                    doc.Id, doc.Pages.Select(p => p.ImageStoredPath).Append(doc.StoredFilePath), ct);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "Files of demo document {DocumentId} could not be deleted.", doc.Id);
            }
        }

        await AddSampleFolderAsync(demoUser, ct);
        logger.LogInformation("The demo account was reset.");
    }

    private async Task AddSampleFolderAsync(User demoUser, CancellationToken ct)
    {
        var sampleFolder = new VirtualFolder
        {
            Id = Guid.NewGuid(),
            Name = "Sample Documents",
            Slug = SampleFolderSlug,
            CreatedByUserId = demoUser.Id,
            CreatedAtUtc = DateTime.UtcNow
        };
        db.Folders.Add(sampleFolder);

        var sampleDir = ResolveSampleDocumentsDirectory(environment.ContentRootPath);
        if (sampleDir is null)
        {
            logger.LogInformation("The sample documents were not found; the demo account starts with an empty folder.");
        }

        var documentIds = new List<Guid>();
        foreach (var (fileName, languageHint) in sampleDir is null ? [] : SampleFiles)
        {
            var filePath = Path.Combine(sampleDir!, fileName);
            if (!File.Exists(filePath))
            {
                continue;
            }

            await using var stream = File.OpenRead(filePath);
            var (isValid, error, mimeType) = fileStorage.ValidateUpload(fileName, null, stream.Length, stream);
            if (!isValid)
            {
                logger.LogWarning("Skipping invalid demo sample {FileName}: {Error}", fileName, error);
                continue;
            }

            stream.Position = 0;
            var contentHash = await ContentHasher.HashAsync(stream, ct);
            stream.Position = 0;
            var docId = Guid.NewGuid();
            db.Documents.Add(new Document
            {
                Id = docId,
                FolderId = sampleFolder.Id,
                OriginalFileName = fileName,
                StoredFilePath = await fileStorage.SaveOriginalAsync(docId, Path.GetExtension(fileName), stream, ct),
                MimeType = mimeType,
                FileSizeBytes = stream.Length,
                ContentHash = contentHash,
                LanguageHint = languageHint,
                Status = DocumentStatus.Pending,
                UploadedByUserId = demoUser.Id,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
            documentIds.Add(docId);
        }

        await db.SaveChangesAsync(ct);
        documentIds.ForEach(processingQueue.Enqueue);
    }

    private string? ResolveSampleDocumentsDirectory(string contentRootPath)
    {
        var configured = configuration["DemoSeed:SampleDocumentsPath"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var candidate = Path.IsPathRooted(configured)
                ? configured
                : Path.GetFullPath(Path.Combine(contentRootPath, configured));
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        if (Directory.Exists("/app/sample-documents"))
        {
            return "/app/sample-documents";
        }

        var current = new DirectoryInfo(contentRootPath);
        while (current is not null)
        {
            var probe = Path.Combine(current.FullName, "sample-documents");
            if (Directory.Exists(probe))
            {
                return probe;
            }

            current = current.Parent;
        }

        return null;
    }
}
