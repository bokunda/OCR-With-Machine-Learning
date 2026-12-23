namespace GlyphLedger.Domain.Entities;

public class OcrLine
{
    public Guid Id { get; set; }
    public Guid DocumentId { get; set; }
    public Document? Document { get; set; }

    public int PageNumber { get; set; }
    public int LineIndex { get; set; }
    public string Text { get; set; } = string.Empty;
    /// <summary>What the OCR engine read, kept so corrections can be measured against it.</summary>
    public string OriginalText { get; set; } = string.Empty;

    /// <summary>Case-, accent- and script-insensitive form of <see cref="Text"/>; maintained when the row is saved.</summary>
    public string SearchText { get; set; } = string.Empty;

    /// <summary>A person has corrected or approved this line.</summary>
    public bool IsReviewed { get; set; }
    public double Confidence { get; set; }
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
}
