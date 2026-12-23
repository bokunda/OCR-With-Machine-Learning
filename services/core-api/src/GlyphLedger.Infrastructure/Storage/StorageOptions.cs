namespace GlyphLedger.Infrastructure.Storage;

public enum StorageProvider
{
    Local,
    S3
}

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    public StorageProvider Provider { get; set; } = StorageProvider.Local;
    public string RootPath { get; set; } = "storage";
    public S3StorageOptions S3 { get; set; } = new();
}

/// <summary>A bucket on any S3-compatible service, such as Hetzner Object Storage.</summary>
public sealed class S3StorageOptions
{
    public string Endpoint { get; set; } = string.Empty;
    public string Region { get; set; } = string.Empty;
    public string Bucket { get; set; } = string.Empty;
    public string AccessKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;

    public bool IsComplete =>
        Uri.TryCreate(Endpoint, UriKind.Absolute, out _)
        && new[] { Region, Bucket, AccessKey, SecretKey }.All(value => !string.IsNullOrWhiteSpace(value));
}
