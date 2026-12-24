using System.Security.Cryptography;

namespace GlyphLedger.Infrastructure.Documents;

/// <summary>Identifies a file by its content, so the same scan is recognized under any name.</summary>
public static class ContentHasher
{
    public static async Task<string> HashAsync(Stream content, CancellationToken ct) =>
        Convert.ToHexStringLower(await SHA256.HashDataAsync(content, ct));
}
