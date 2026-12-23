namespace GlyphLedger.Domain.Entities;

public class DocumentPage
{
    public Guid Id { get; set; }
    public Guid DocumentId { get; set; }
    public Document? Document { get; set; }

    public int PageNumber { get; set; }
    public string ImageStoredPath { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public string FaceBoxesJson { get; set; } = "[]";
}
