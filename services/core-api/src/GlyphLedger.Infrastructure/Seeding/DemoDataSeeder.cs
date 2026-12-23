using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Documents;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GlyphLedger.Infrastructure.Seeding;

/// <summary>
/// Seeds the initial demo reviewer account, Sample Documents folder, and sample OCR documents on first startup.
/// </summary>
public sealed class DemoDataSeeder(
    GlyphLedgerDbContext db,
    IPasswordHasher<User> passwordHasher,
    IFileStorageService fileStorage,
    IAiEngineClient aiClient,
    IConfiguration configuration,
    ILogger<DemoDataSeeder> logger)
{
    private static readonly (string FileName, string LanguageHint)[] SampleFiles =
    [
        ("id-driver-license.png", "auto"),
        ("form-application.jpg", "auto"),
        ("doc-article.jpg", "auto"),
        ("doc-serbian-enzynorm.png", "srp")
    ];

    public async Task SeedAsync(string contentRootPath, CancellationToken ct)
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
            Username = "demo",
            Email = "demo@glyphledger.local",
            FirstName = "Demo",
            LastName = "Reviewer",
            CreatedAtUtc = now
        };
        demoUser.PasswordHash = passwordHasher.HashPassword(demoUser, "Demo1234!");

        var sampleFolder = new VirtualFolder
        {
            Id = Guid.NewGuid(),
            Name = "Sample Documents",
            Slug = "sample-documents",
            CreatedByUserId = demoUser.Id,
            CreatedAtUtc = now
        };

        db.Users.Add(demoUser);
        db.Folders.Add(sampleFolder);
        await db.SaveChangesAsync(ct);

        var sampleDir = ResolveSampleDocumentsDirectory(contentRootPath);
        if (sampleDir is null)
        {
            logger.LogInformation("DemoSeed sample documents directory not found; seeded demo user and folder only.");
            return;
        }

        foreach (var (fileName, languageHint) in SampleFiles)
        {
            var filePath = Path.Combine(sampleDir, fileName);
            if (!File.Exists(filePath))
            {
                continue;
            }

            var docId = Guid.NewGuid();
            string? storedPath = null;
            List<string> savedPaths = [];

            try
            {
                var fileInfo = new FileInfo(filePath);
                await using var stream = File.OpenRead(filePath);
                var (isValid, error, mimeType) = fileStorage.ValidateUpload(fileName, null, fileInfo.Length, stream);
                if (!isValid)
                {
                    logger.LogWarning("Skipping invalid demo sample {FileName}: {Error}", fileName, error);
                    continue;
                }

                var ext = Path.GetExtension(fileName).ToLowerInvariant();
                storedPath = await fileStorage.SaveOriginalAsync(docId, ext, stream, ct);
                savedPaths.Add(storedPath);

                stream.Position = 0;
                var aiResult = await aiClient.AnalyzeDocumentAsync(stream, fileName, languageHint, ct);

                var doc = new Document
                {
                    Id = docId,
                    FolderId = sampleFolder.Id,
                    OriginalFileName = fileName,
                    StoredFilePath = storedPath,
                    MimeType = mimeType,
                    FileSizeBytes = fileInfo.Length,
                    LanguageHint = languageHint,
                    UploadedByUserId = demoUser.Id,
                    CreatedAtUtc = DateTime.UtcNow,
                    UpdatedAtUtc = DateTime.UtcNow
                };

                var (pages, lines) = await DocumentPipelineMapper.BuildPagesAndApplyAnalysisAsync(
                    doc, aiResult, storedPath, fileStorage, ct);
                savedPaths.AddRange(pages.Select(p => p.ImageStoredPath));
                doc.Pages = pages;
                doc.Lines = lines;

                db.Documents.Add(doc);
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or InvalidOperationException)
            {
                logger.LogWarning(ex, "DemoSeed could not analyze {FileName} via AI engine; continuing startup.", fileName);
                if (savedPaths.Count > 0)
                {
                    try
                    {
                        await fileStorage.DeleteDocumentFilesAsync(docId, savedPaths, CancellationToken.None);
                    }
                    catch
                    {
                        // Best-effort cleanup
                    }
                }
            }
        }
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
