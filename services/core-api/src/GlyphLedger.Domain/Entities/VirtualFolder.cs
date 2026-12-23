namespace GlyphLedger.Domain.Entities;

public class VirtualFolder
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public Guid CreatedByUserId { get; set; }
    public User? CreatedByUser { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<FolderMember> Members { get; set; } = new List<FolderMember>();
    public ICollection<CustomField> CustomFields { get; set; } = new List<CustomField>();
    public ICollection<Document> Documents { get; set; } = new List<Document>();
}
