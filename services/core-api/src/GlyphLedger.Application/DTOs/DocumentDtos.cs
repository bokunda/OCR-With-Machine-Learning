using System.Text.Json;
using GlyphLedger.Domain.Entities;

namespace GlyphLedger.Application.DTOs;

public record BoundingBoxDto(double X1, double Y1, double X2, double Y2);

public record ExplainabilityDto(
    IReadOnlyList<string> TopTokens,
    IReadOnlyList<string> Signals);

public record OcrLineItemDto(
    Guid Id,
    int PageNumber,
    int LineIndex,
    string Text,
    string OriginalText,
    bool IsReviewed,
    double Confidence,
    double X1,
    double Y1,
    double X2,
    double Y2);

/// <summary>Rows of cells; a cell lists the index of every line of the page that is in it.</summary>
public record DocumentTableDto(BoundingBoxDto Box, IReadOnlyList<IReadOnlyList<IReadOnlyList<int>>> Rows);

public record DocumentPageDto(
    int PageNumber,
    int Width,
    int Height,
    string ImageUrl,
    IReadOnlyList<BoundingBoxDto> FaceBoxes,
    IReadOnlyList<OcrLineItemDto> Lines,
    IReadOnlyList<DocumentTableDto> Tables);

/// <summary>
/// A QR code or barcode. The kind says what the fields mean: "payment" (NBS IPS), "fiscal_receipt", "link" or "text".
/// Problems names the fields whose check digits do not add up.
/// </summary>
public record DocumentCodeDto(
    int PageNumber,
    string Format,
    string Text,
    string Kind,
    Dictionary<string, string> Fields,
    IReadOnlyList<string> Problems,
    BoundingBoxDto Box);

/// <summary>
/// A field the folder's owner added. A number is written as 1234.50 and a date as 2026-02-03, unless a person typed it.
/// </summary>
public record CustomFieldValueDto(Guid Id, string Name, CustomFieldType Type, string? Value, bool IsCorrected);

public record DocumentSummaryDto(
    Guid Id,
    Guid FolderId,
    string OriginalFileName,
    string MimeType,
    long FileSizeBytes,
    int PageCount,
    DocumentStatus Status,
    bool HasFace,
    DocumentCategory PredictedType,
    double Confidence,
    DocumentCategory? ConfirmedType,
    bool IsConfirmed,
    Guid? LockedByUserId,
    string? LockedByUsername,
    string UploadedByUsername,
    DateTime CreatedAtUtc,
    int LinesToReview);

public record DocumentDetailDto(
    Guid Id,
    Guid FolderId,
    string FolderName,
    string OriginalFileName,
    string MimeType,
    long FileSizeBytes,
    int PageCount,
    string LanguageHint,
    DocumentStatus Status,
    string? ErrorMessage,
    bool HasFace,
    int FaceCount,
    DocumentCategory PredictedType,
    double Confidence,
    Dictionary<string, double> Probabilities,
    ExplainabilityDto Explainability,
    DocumentCategory? ConfirmedType,
    bool IsConfirmed,
    string ModelVersion,
    JsonElement ExtractedFields,
    IReadOnlyList<string> CorrectedFields,
    Guid? LockedByUserId,
    string? LockedByUsername,
    DateTime? LockAcquiredAtUtc,
    string UploadedByUsername,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    IReadOnlyList<DocumentPageDto> Pages,
    IReadOnlyList<DocumentCodeDto> Codes,
    IReadOnlyList<CustomFieldValueDto> CustomFields);

/// <summary>Four [x, y] corners as fractions of the photo, clockwise from the top left; null when none are clear.</summary>
public record PageCornersDto(double[][]? Corners);

/// <summary>Where the uploaded file already is.</summary>
public record DuplicateDocumentDto(Guid DocumentId, string FileName, Guid FolderId, string FolderName);

public record UpdateLineItemDto(Guid Id, string Text);

public record UpdateDocumentLinesRequest(IReadOnlyList<UpdateLineItemDto> Lines);

/// <summary>New values by field name, or "custom:{id}" for a folder's own field; null goes back to the extracted value.</summary>
public record UpdateFieldsRequest(Dictionary<string, string?> Fields);

public record ConfirmDocumentTypeRequest(DocumentCategory ConfirmedType);

public record ReanalyzeDocumentRequest(string? LanguageHint);

public record ViewerPresenceDto(Guid UserId, string Username);

public record LockStateDto(
    Guid DocumentId,
    bool IsLocked,
    Guid? LockedByUserId,
    string? LockedByUsername,
    DateTime? AcquiredAtUtc);
