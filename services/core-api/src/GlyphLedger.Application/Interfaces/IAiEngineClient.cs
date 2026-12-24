using System.Text.Json;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Domain.Entities;

namespace GlyphLedger.Application.Interfaces;

public record AiOcrLineResult(
    int LineIndex,
    string Text,
    double Confidence,
    BoundingBoxDto Bbox);

public record AiCodeResult(
    string Format,
    string Text,
    string Kind,
    Dictionary<string, string> Fields,
    IReadOnlyList<string> Problems,
    BoundingBoxDto Bbox);

public record AiPageResult(
    int PageNumber,
    int Width,
    int Height,
    string? RenderedPngBase64,
    IReadOnlyList<AiOcrLineResult> Lines,
    IReadOnlyList<BoundingBoxDto> Faces,
    IReadOnlyList<AiCodeResult>? Codes = null,
    IReadOnlyList<DocumentTableDto>? Tables = null);

public record AiClassificationResult(
    DocumentCategory PredictedCategory,
    double Confidence,
    Dictionary<string, double> Probabilities,
    string ModelVersion,
    ExplainabilityDto Explainability);

public record AiAnalyzeResult(
    int PageCount,
    IReadOnlyList<AiPageResult> Pages,
    string FullText,
    bool HasFace,
    int FaceCount,
    AiClassificationResult Classification,
    JsonElement ExtractedFields,
    string OcrEngineUsed);

/// <param name="ConfirmedType">Fields are read for this type, when a person confirmed one, instead of the predicted.</param>
public record AiClassifyRequest(
    IReadOnlyList<DocumentPageDto> Pages,
    IReadOnlyList<DocumentCodeDto> Codes,
    bool HasFace,
    DocumentCategory? ConfirmedType);

public record AiClassifyResult(
    AiClassificationResult Classification,
    JsonElement ExtractedFields);

public interface IAiEngineClient
{
    Task<AiAnalyzeResult> AnalyzeDocumentAsync(
        Stream fileStream,
        string fileName,
        string languageHint,
        DocumentCategory? confirmedType,
        CancellationToken ct);

    Task<AiClassifyResult> ClassifyTextAsync(AiClassifyRequest request, CancellationToken ct);

    /// <summary>The original file as a PDF whose text, taken from the pages' lines, can be searched and copied.</summary>
    Task<byte[]> BuildSearchablePdfAsync(
        Stream fileStream,
        string fileName,
        IReadOnlyList<DocumentPageDto> pages,
        CancellationToken ct);

    /// <summary>Four [x, y] corners of the sheet in a photo, clockwise from the top left, or null when none are clear.</summary>
    Task<double[][]?> FindPageCornersAsync(Stream photo, CancellationToken ct);

    Task<ActiveLearningResultDto> AddActiveLearningSampleAsync(
        string fullText,
        DocumentCategory category,
        bool hasFace,
        bool autoRetrain,
        string source,
        CancellationToken ct);

    /// <summary>Forgets every training sample a source confirmed and retrains if there were any.</summary>
    Task RemoveActiveLearningSamplesAsync(string source, CancellationToken ct);

    Task<ModelMetricsDto> GetMetricsAsync(CancellationToken ct);

    Task<ModelMetricsDto> TriggerRetrainAsync(CancellationToken ct);
}
