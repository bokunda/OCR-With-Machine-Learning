namespace GlyphLedger.Infrastructure.Storage;

/// <summary>
/// Validates uploaded document files against size caps, extension whitelists, and magic-byte signatures.
/// </summary>
public static class FileSignatureValidator
{
    public const long MaxFileSizeBytes = 20_971_520; // 20 MB

    private static readonly Dictionary<string, string> AllowedMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".tiff"] = "image/tiff",
        [".tif"] = "image/tiff",
        [".pdf"] = "application/pdf"
    };

    private static readonly byte[] PngMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegMagic = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] PdfMagic = [0x25, 0x50, 0x44, 0x46]; // %PDF
    private static readonly byte[] RiffMagic = [0x52, 0x49, 0x46, 0x46]; // RIFF
    private static readonly byte[] WebpMagic = [0x57, 0x45, 0x42, 0x50]; // WEBP
    private static readonly byte[] TiffLeMagic = [0x49, 0x49, 0x2A, 0x00];
    private static readonly byte[] TiffBeMagic = [0x4D, 0x4D, 0x00, 0x2A];

    public static (bool IsValid, string? Error, string DetectedMimeType) Validate(
        string fileName,
        long length,
        Stream headerStream)
    {
        if (length <= 0)
        {
            return (false, "File is empty.", string.Empty);
        }

        if (length > MaxFileSizeBytes)
        {
            return (false, $"File exceeds the maximum allowed size of {MaxFileSizeBytes} bytes (20 MB).", string.Empty);
        }

        var extension = Path.GetExtension(fileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(extension) || !AllowedMimeTypes.TryGetValue(extension, out var mimeType))
        {
            return (false, $"Unsupported file extension '{extension}'. Allowed: .png, .jpg, .jpeg, .webp, .tiff, .tif, .pdf.", string.Empty);
        }

        Span<byte> header = stackalloc byte[12];
        var originalPosition = headerStream.CanSeek ? headerStream.Position : 0;
        var bytesRead = 0;

        try
        {
            while (bytesRead < header.Length)
            {
                var read = headerStream.Read(header[bytesRead..]);
                if (read == 0)
                {
                    break;
                }

                bytesRead += read;
            }
        }
        finally
        {
            if (headerStream.CanSeek)
            {
                headerStream.Position = originalPosition;
            }
        }

        var slice = header[..bytesRead];
        var signatureValid = extension.ToLowerInvariant() switch
        {
            ".png" => StartsWith(slice, PngMagic),
            ".jpg" or ".jpeg" => StartsWith(slice, JpegMagic),
            ".pdf" => StartsWith(slice, PdfMagic),
            ".webp" => slice.Length >= 12
                && slice[..4].SequenceEqual(RiffMagic)
                && slice[8..12].SequenceEqual(WebpMagic),
            ".tiff" or ".tif" => StartsWith(slice, TiffLeMagic) || StartsWith(slice, TiffBeMagic),
            _ => false
        };

        if (!signatureValid)
        {
            return (false, $"File signature does not match declared extension '{extension}'.", string.Empty);
        }

        return (true, null, mimeType);
    }

    private static bool StartsWith(ReadOnlySpan<byte> buffer, ReadOnlySpan<byte> magic) =>
        buffer.Length >= magic.Length && buffer[..magic.Length].SequenceEqual(magic);
}
