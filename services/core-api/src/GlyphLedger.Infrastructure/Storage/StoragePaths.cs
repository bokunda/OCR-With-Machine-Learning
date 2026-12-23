namespace GlyphLedger.Infrastructure.Storage;

/// <summary>Relative paths of stored files, the same for every storage provider.</summary>
internal static class StoragePaths
{
    public static string Folder(Guid documentId) => $"{documentId:D}/";

    public static string Original(Guid documentId, string extension) =>
        $"{Folder(documentId)}original{NormalizeExtension(extension)}";

    public static string RenderedPage(Guid documentId, int pageNumber) =>
        $"{Folder(documentId)}page_{pageNumber}.png";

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
