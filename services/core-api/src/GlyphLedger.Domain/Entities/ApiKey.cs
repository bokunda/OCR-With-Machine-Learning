namespace GlyphLedger.Domain.Entities;

/// <summary>Lets a program act as its owner. Only a hash is stored; the key itself is shown once.</summary>
public class ApiKey
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public User? User { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The first characters of the key, to tell keys apart in a list.</summary>
    public string Prefix { get; set; } = string.Empty;

    /// <summary>SHA-256. The key is random and long, so a slow password hash would add nothing.</summary>
    public string KeyHash { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsedAtUtc { get; set; }
}
