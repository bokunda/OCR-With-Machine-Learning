namespace GlyphLedger.Domain.Entities;

/// <summary>Someone other than the owner who may read and edit a folder's documents.</summary>
public class FolderMember
{
    public Guid FolderId { get; set; }
    public VirtualFolder? Folder { get; set; }

    public Guid UserId { get; set; }
    public User? User { get; set; }
}
