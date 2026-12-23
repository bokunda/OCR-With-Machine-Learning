namespace GlyphLedger.Domain.Entities;

public static class ReviewPolicy
{
    /// <summary>
    /// Lines read with less confidence than this wait for a person. The OCR engine scores nearly every correct line
    /// above 0.95, while every misread line in the sample documents falls below it.
    /// The web app colors confidence with the same limit (CategoryBadge.tsx).
    /// </summary>
    public const double ConfidenceThreshold = 0.95;
}
