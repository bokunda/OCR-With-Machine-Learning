using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;

namespace GlyphLedger.Infrastructure.Documents;

/// <summary>Applies people's corrections to a loaded document's text and keeps its type and fields in step.</summary>
public sealed class DocumentTextService(IAiEngineClient aiClient)
{
    /// <summary>A line whose text a person changed counts as reviewed.</summary>
    public static bool SetText(OcrLine line, string? text)
    {
        text ??= string.Empty;
        if (line.Text == text)
        {
            return false;
        }

        line.Text = text;
        line.IsReviewed = true;
        return true;
    }

    /// <exception cref="HttpRequestException">The AI engine is unavailable; the document is left unchanged.</exception>
    public async Task ReclassifyAsync(Document doc, CancellationToken ct)
    {
        var lines = OrderedText(doc);
        var result = await aiClient.ClassifyTextAsync(string.Join("\n", lines), lines, doc.HasFace, ct);
        DocumentPipelineMapper.ApplyClassificationResult(doc, result);
    }

    public static List<string> OrderedText(Document doc) => doc.Lines
        .OrderBy(l => l.PageNumber)
        .ThenBy(l => l.LineIndex)
        .Select(l => l.Text)
        .ToList();
}
