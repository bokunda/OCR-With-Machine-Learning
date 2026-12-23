using GlyphLedger.Application.DTOs;
namespace GlyphLedger.Application.Interfaces;

public interface IFileStorageService
{
    (bool IsValid, ApiError? Error, string DetectedMimeType) ValidateUpload(
        string fileName,
        string? contentType,
        long length,
        Stream headerStream);

    Task<string> SaveOriginalAsync(
        Guid documentId,
        string extension,
        Stream content,
        CancellationToken ct);

    Task<string> SaveRenderedPagePngAsync(
        Guid documentId,
        int pageNumber,
        byte[] pngBytes,
        CancellationToken ct);

    Task<Stream?> OpenReadAsync(string storedRelativePath, CancellationToken ct);

    Task DeleteDocumentFilesAsync(
        Guid documentId,
        IEnumerable<string> storedPaths,
        CancellationToken ct);
}
