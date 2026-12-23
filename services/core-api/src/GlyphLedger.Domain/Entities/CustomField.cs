namespace GlyphLedger.Domain.Entities;

public enum CustomFieldType
{
    Text,
    Number,
    Date
}

/// <summary>A value the folder's owner wants read from every document in it, such as "Contract number".</summary>
public class CustomField
{
    public Guid Id { get; set; }
    public Guid FolderId { get; set; }
    public VirtualFolder? Folder { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>What the value is called on paper, one label per line.</summary>
    public string Labels { get; set; } = string.Empty;

    public CustomFieldType Type { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
