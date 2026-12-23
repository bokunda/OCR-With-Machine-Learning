using GlyphLedger.Application.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GlyphLedger.Infrastructure.Storage;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";
    public string RootPath { get; set; } = "storage";
}

/// <summary>
/// Stores document originals and rendered page images on local disk outside webroot.
/// </summary>
public sealed class LocalFileStorageService : IFileStorageService
{
    private readonly string _rootPath;
    private readonly string _rootWithSeparator;
    private readonly ILogger<LocalFileStorageService> _logger;

    public LocalFileStorageService(
        IOptions<StorageOptions> options,
        ILogger<LocalFileStorageService> logger)
    {
        _logger = logger;
        var configured = string.IsNullOrWhiteSpace(options.Value.RootPath) ? "storage" : options.Value.RootPath;
        _rootPath = Path.GetFullPath(configured);
        _rootWithSeparator = _rootPath.EndsWith(Path.DirectorySeparatorChar)
            ? _rootPath
            : _rootPath + Path.DirectorySeparatorChar;
    }

    public (bool IsValid, string? Error, string DetectedMimeType) ValidateUpload(
        string fileName,
        string? contentType,
        long length,
        Stream headerStream) =>
        FileSignatureValidator.Validate(fileName, length, headerStream);

    public async Task<string> SaveOriginalAsync(
        Guid documentId,
        string extension,
        Stream content,
        CancellationToken ct)
    {
        var normalizedExt = NormalizeExtension(extension);
        var relativePath = $"{documentId:D}/original{normalizedExt}";
        var fullPath = ResolveSafePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        if (content.CanSeek)
        {
            content.Position = 0;
        }

        await using var fileStream = new FileStream(
            fullPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81_920,
            useAsync: true);
        await content.CopyToAsync(fileStream, ct);

        return relativePath;
    }

    public async Task<string> SaveRenderedPagePngAsync(
        Guid documentId,
        int pageNumber,
        byte[] pngBytes,
        CancellationToken ct)
    {
        var relativePath = $"{documentId:D}/page_{pageNumber}.png";
        var fullPath = ResolveSafePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        await File.WriteAllBytesAsync(fullPath, pngBytes, ct);
        return relativePath;
    }

    public Task<Stream?> OpenReadAsync(string storedRelativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(storedRelativePath))
        {
            return Task.FromResult<Stream?>(null);
        }

        var fullPath = ResolveSafePath(storedRelativePath);
        if (!File.Exists(fullPath))
        {
            return Task.FromResult<Stream?>(null);
        }

        Stream stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81_920,
            useAsync: true);
        return Task.FromResult<Stream?>(stream);
    }

    public Task DeleteDocumentFilesAsync(
        Guid documentId,
        IEnumerable<string> storedPaths,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        foreach (var storedPath in storedPaths.Distinct(StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(storedPath))
            {
                continue;
            }

            var fullPath = ResolveSafePath(storedPath);
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }

        var docDir = ResolveSafePath(documentId.ToString("D"));
        if (Directory.Exists(docDir))
        {
            try
            {
                Directory.Delete(docDir, recursive: true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not remove document directory {DocumentDir}", docDir);
            }
        }

        return Task.CompletedTask;
    }

    private string ResolveSafePath(string relativePath)
    {
        var sanitized = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(_rootPath, sanitized));
        if (!fullPath.StartsWith(_rootWithSeparator, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(fullPath, _rootPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Path '{relativePath}' escapes configured storage root.");
        }

        return fullPath;
    }

    private static string NormalizeExtension(string extension)
    {
        var clean = (extension ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(clean))
        {
            return string.Empty;
        }

        if (!clean.StartsWith('.'))
        {
            clean = "." + clean;
        }

        if (clean.Any(c => c != '.' && !char.IsAsciiLetterOrDigit(c)))
        {
            throw new ArgumentException($"Invalid file extension '{extension}'.", nameof(extension));
        }

        return clean;
    }
}
