namespace GlyphLedger.Domain.Entities;

public class OcrLine
{
    public Guid Id { get; set; }
    public Guid DocumentId { get; set; }
    public Document? Document { get; set; }

    public int PageNumber { get; set; }
    public int LineIndex { get; set; }
    public string Text { get; set; } = string.Empty;
    public double Confidence { get; set; }
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
}
