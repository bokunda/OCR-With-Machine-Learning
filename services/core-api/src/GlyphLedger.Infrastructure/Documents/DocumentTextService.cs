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
        var result = await ClassifyAsync(doc, doc.ConfirmedType, ct);
        DocumentPipelineMapper.ApplyClassificationResult(doc, result);
    }

    /// <summary>Reads the fields again for the type a person confirmed; what the model predicted stays on record.</summary>
    /// <exception cref="HttpRequestException">The AI engine is unavailable; the document is left unchanged.</exception>
    public async Task ReadFieldsForAsync(Document doc, DocumentCategory type, CancellationToken ct) =>
        doc.ExtractedFieldsJson = (await ClassifyAsync(doc, type, ct)).ExtractedFields.GetRawText();

    private Task<AiClassifyResult> ClassifyAsync(Document doc, DocumentCategory? type, CancellationToken ct) =>
        aiClient.ClassifyTextAsync(
            new AiClassifyRequest(
                DocumentPipelineMapper.ToPageDtos(doc), DocumentPipelineMapper.ReadCodes(doc), doc.HasFace, type),
            ct);

    public static List<string> OrderedText(Document doc) => doc.Lines
        .OrderBy(l => l.PageNumber)
        .ThenBy(l => l.LineIndex)
        .Select(l => l.Text)
        .ToList();
}
