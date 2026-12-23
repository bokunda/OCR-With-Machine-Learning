namespace GlyphLedger.Domain.Entities;

public class User
{
    public Guid Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<VirtualFolder> Folders { get; set; } = new List<VirtualFolder>();
    public ICollection<Document> UploadedDocuments { get; set; } = new List<Document>();
    public ICollection<Document> LockedDocuments { get; set; } = new List<Document>();
    public ICollection<RefreshToken> RefreshTokens { get; set; } = new List<RefreshToken>();
}
