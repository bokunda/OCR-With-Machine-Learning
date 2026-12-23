using System.Text.Json;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Domain.Entities;

namespace GlyphLedger.Application.Interfaces;

public record AiOcrLineResult(
    int LineIndex,
    string Text,
    double Confidence,
    BoundingBoxDto Bbox);

public record AiPageResult(
    int PageNumber,
    int Width,
    int Height,
    string? RenderedPngBase64,
    IReadOnlyList<AiOcrLineResult> Lines,
    IReadOnlyList<BoundingBoxDto> Faces);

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

public record AiClassifyResult(
    AiClassificationResult Classification,
    JsonElement ExtractedFields);

public interface IAiEngineClient
{
    Task<AiAnalyzeResult> AnalyzeDocumentAsync(
        Stream fileStream,
        string fileName,
        string languageHint,
        CancellationToken ct);

    Task<AiClassifyResult> ClassifyTextAsync(
        string fullText,
        IReadOnlyList<string> lines,
        bool hasFace,
        CancellationToken ct);

    Task<ActiveLearningResultDto> AddActiveLearningSampleAsync(
        string fullText,
        DocumentCategory category,
        bool hasFace,
        bool autoRetrain,
        CancellationToken ct);

    Task<ModelMetricsDto> GetMetricsAsync(CancellationToken ct);

    Task<ModelMetricsDto> TriggerRetrainAsync(CancellationToken ct);
}
