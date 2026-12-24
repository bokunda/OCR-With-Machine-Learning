using System.Text.Json;
using System.Text.Json.Serialization;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;

namespace GlyphLedger.Infrastructure.Documents;

/// <summary>
/// Shared mapping and AI-analysis persistence helpers used by both API controllers and demo seeding.
/// </summary>
public static class DocumentPipelineMapper
{
    public static readonly JsonSerializerOptions DbJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static async Task<(List<DocumentPage> Pages, List<OcrLine> Lines)> BuildPagesAndApplyAnalysisAsync(
        Document doc,
        AiAnalyzeResult aiResult,
        string storedOriginalPath,
        IFileStorageService fileStorage,
        CancellationToken ct)
    {
        doc.PageCount = Math.Max(1, aiResult.PageCount);
        doc.Status = DocumentStatus.Ready;
        doc.ErrorMessage = null;
        doc.HasFace = aiResult.HasFace;
        doc.FaceCount = aiResult.FaceCount;
        doc.CodesJson = JsonSerializer.Serialize(
            aiResult.Pages.OrderBy(p => p.PageNumber).SelectMany(p => (p.Codes ?? []).Select(c =>
                new DocumentCodeDto(p.PageNumber, c.Format, c.Text, c.Kind, c.Fields, c.Problems, c.Bbox))),
            DbJsonOptions);
        ApplyClassificationCore(doc, aiResult.Classification, aiResult.ExtractedFields);

        var pages = new List<DocumentPage>(aiResult.Pages.Count);
        var lines = new List<OcrLine>();

        foreach (var pageResult in aiResult.Pages.OrderBy(p => p.PageNumber))
        {
            var imageStoredPath = storedOriginalPath;
            if (!string.IsNullOrWhiteSpace(pageResult.RenderedPngBase64))
            {
                var pngBytes = Convert.FromBase64String(pageResult.RenderedPngBase64);
                imageStoredPath = await fileStorage.SaveRenderedPagePngAsync(
                    doc.Id,
                    pageResult.PageNumber,
                    pngBytes,
                    ct);
            }

            pages.Add(new DocumentPage
            {
                Id = Guid.NewGuid(),
                DocumentId = doc.Id,
                PageNumber = pageResult.PageNumber,
                ImageStoredPath = imageStoredPath,
                Width = pageResult.Width,
                Height = pageResult.Height,
                FaceBoxesJson = JsonSerializer.Serialize(pageResult.Faces, DbJsonOptions),
                TablesJson = JsonSerializer.Serialize(pageResult.Tables ?? [], DbJsonOptions)
            });

            foreach (var lineResult in pageResult.Lines.OrderBy(l => l.LineIndex))
            {
                lines.Add(new OcrLine
                {
                    Id = Guid.NewGuid(),
                    DocumentId = doc.Id,
                    PageNumber = pageResult.PageNumber,
                    LineIndex = lineResult.LineIndex,
                    Text = lineResult.Text,
                    OriginalText = lineResult.Text,
                    Confidence = lineResult.Confidence,
                    X1 = lineResult.Bbox.X1,
                    Y1 = lineResult.Bbox.Y1,
                    X2 = lineResult.Bbox.X2,
                    Y2 = lineResult.Bbox.Y2
                });
            }
        }

        return (pages, lines);
    }

    public static void ApplyClassificationResult(Document doc, AiClassifyResult classifyResult)
    {
        ApplyClassificationCore(doc, classifyResult.Classification, classifyResult.ExtractedFields);
        doc.UpdatedAtUtc = DateTime.UtcNow;
    }

    private static void ApplyClassificationCore(
        Document doc,
        AiClassificationResult classification,
        JsonElement extractedFields)
    {
        doc.PredictedType = classification.PredictedCategory;
        doc.Confidence = classification.Confidence;
        doc.ProbabilitiesJson = JsonSerializer.Serialize(classification.Probabilities, DbJsonOptions);
        doc.ExplainabilityJson = JsonSerializer.Serialize(classification.Explainability, DbJsonOptions);
        doc.ExtractedFieldsJson = extractedFields.ValueKind == JsonValueKind.Undefined
            ? "{}"
            : extractedFields.GetRawText();
        doc.ModelVersion = string.IsNullOrWhiteSpace(classification.ModelVersion) ? "v1" : classification.ModelVersion;
    }

    public static DocumentSummaryDto ToSummaryDto(Document doc, IDocumentLockTracker lockTracker, int linesToReview)
    {
        var lockState = lockTracker.GetLockState(doc.Id);
        return new DocumentSummaryDto(
            Id: doc.Id,
            FolderId: doc.FolderId,
            OriginalFileName: doc.OriginalFileName,
            MimeType: doc.MimeType,
            FileSizeBytes: doc.FileSizeBytes,
            PageCount: doc.PageCount,
            Status: doc.Status,
            HasFace: doc.HasFace,
            PredictedType: doc.PredictedType,
            Confidence: doc.Confidence,
            ConfirmedType: doc.ConfirmedType,
            IsConfirmed: doc.IsConfirmed,
            LockedByUserId: lockState.LockedByUserId,
            LockedByUsername: lockState.LockedByUsername,
            UploadedByUsername: doc.UploadedByUser?.Username ?? string.Empty,
            CreatedAtUtc: doc.CreatedAtUtc,
            LinesToReview: linesToReview);
    }

    public static DocumentDetailDto ToDetailDto(Document doc, IDocumentLockTracker lockTracker)
    {
        var lockState = lockTracker.GetLockState(doc.Id);

        var probabilities = DeserializeOrDefault(
            doc.ProbabilitiesJson,
            static () => new Dictionary<string, double>());

        var explainability = DeserializeOrDefault(
            doc.ExplainabilityJson,
            static () => new ExplainabilityDto([], []));

        var (extractedFields, correctedFields) = ApplyFieldCorrections(doc);
        var pages = ToPageDtos(doc);

        return new DocumentDetailDto(
            Id: doc.Id,
            FolderId: doc.FolderId,
            FolderName: doc.Folder?.Name ?? string.Empty,
            OriginalFileName: doc.OriginalFileName,
            MimeType: doc.MimeType,
            FileSizeBytes: doc.FileSizeBytes,
            PageCount: doc.PageCount,
            LanguageHint: doc.LanguageHint,
            Status: doc.Status,
            ErrorMessage: doc.ErrorMessage,
            HasFace: doc.HasFace,
            FaceCount: doc.FaceCount,
            PredictedType: doc.PredictedType,
            Confidence: doc.Confidence,
            Probabilities: probabilities,
            Explainability: explainability,
            ConfirmedType: doc.ConfirmedType,
            IsConfirmed: doc.IsConfirmed,
            ModelVersion: doc.ModelVersion,
            ExtractedFields: extractedFields,
            CorrectedFields: correctedFields,
            LockedByUserId: lockState.LockedByUserId,
            LockedByUsername: lockState.LockedByUsername,
            LockAcquiredAtUtc: lockState.AcquiredAtUtc,
            UploadedByUsername: doc.UploadedByUser?.Username ?? string.Empty,
            CreatedAtUtc: doc.CreatedAtUtc,
            UpdatedAtUtc: doc.UpdatedAtUtc,
            Pages: pages,
            Codes: ReadCodes(doc),
            CustomFields: CustomFieldReader.Read(doc.Folder, pages, ReadFieldCorrections(doc)));
    }

    public static List<DocumentPageDto> ToPageDtos(Document doc)
    {
        var linesByPage = doc.Lines
            .OrderBy(l => l.PageNumber)
            .ThenBy(l => l.LineIndex)
            .GroupBy(l => l.PageNumber)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<OcrLineItemDto>)g.Select(l => new OcrLineItemDto(
                    l.Id,
                    l.PageNumber,
                    l.LineIndex,
                    l.Text,
                    l.OriginalText,
                    l.IsReviewed,
                    l.Confidence,
                    l.X1,
                    l.Y1,
                    l.X2,
                    l.Y2)).ToList());

        return doc.Pages
            .OrderBy(p => p.PageNumber)
            .Select(p =>
            {
                var faceBoxes = DeserializeOrDefault(
                    p.FaceBoxesJson,
                    static () => new List<BoundingBoxDto>());
                var pageLines = linesByPage.GetValueOrDefault(p.PageNumber, []);
                return new DocumentPageDto(
                    PageNumber: p.PageNumber,
                    Width: p.Width,
                    Height: p.Height,
                    ImageUrl: $"/api/documents/{doc.Id}/pages/{p.PageNumber}/image",
                    FaceBoxes: faceBoxes,
                    Lines: pageLines,
                    Tables: DeserializeOrDefault(p.TablesJson, static () => new List<DocumentTableDto>()));
            })
            .ToList();
    }

    public static List<DocumentCodeDto> ReadCodes(Document doc) =>
        DeserializeOrDefault(doc.CodesJson, static () => new List<DocumentCodeDto>());

    public static Dictionary<string, string> ReadFieldCorrections(Document doc) =>
        DeserializeOrDefault(doc.FieldCorrectionsJson, static () => new Dictionary<string, string>());

    /// <summary>Only single text values can be typed over; lists and counts come from the text itself.</summary>
    public static bool IsEditableField(Document doc, string name) =>
        DeserializeExtractedFields(doc.ExtractedFieldsJson) is { ValueKind: JsonValueKind.Object } fields
        && fields.TryGetProperty(name, out var value)
        && value.ValueKind is JsonValueKind.String or JsonValueKind.Null;

    private static (JsonElement Fields, IReadOnlyList<string> Corrected) ApplyFieldCorrections(Document doc)
    {
        var extracted = DeserializeExtractedFields(doc.ExtractedFieldsJson);
        var corrections = ReadFieldCorrections(doc);
        if (corrections.Count == 0 || extracted.ValueKind != JsonValueKind.Object)
        {
            return (extracted, []);
        }

        var corrected = new List<string>();
        var merged = new Dictionary<string, object?>();
        foreach (var field in extracted.EnumerateObject())
        {
            if (corrections.TryGetValue(field.Name, out var value) && IsEditableField(doc, field.Name))
            {
                merged[field.Name] = value;
                corrected.Add(field.Name);
            }
            else
            {
                merged[field.Name] = field.Value;
            }
        }

        return (JsonSerializer.SerializeToElement(merged), corrected);
    }

    private static T DeserializeOrDefault<T>(string json, Func<T> fallbackFactory)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return fallbackFactory();
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, DbJsonOptions) ?? fallbackFactory();
        }
        catch (JsonException)
        {
            return fallbackFactory();
        }
    }

    private static JsonElement DeserializeExtractedFields(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return JsonSerializer.SerializeToElement(new { });
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(new { });
        }
    }
}
