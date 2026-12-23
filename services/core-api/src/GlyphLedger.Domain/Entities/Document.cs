namespace GlyphLedger.Domain.Entities;

public class Document
{
    public Guid Id { get; set; }
    public Guid FolderId { get; set; }
    public VirtualFolder? Folder { get; set; }

    public string OriginalFileName { get; set; } = string.Empty;
    public string StoredFilePath { get; set; } = string.Empty;
    public string MimeType { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }

    /// <summary>SHA-256 of the original file. Null until documents from before duplicates were recognized are hashed.</summary>
    public string? ContentHash { get; set; }

    public int PageCount { get; set; }
    public string LanguageHint { get; set; } = "auto";

    public DocumentStatus Status { get; set; } = DocumentStatus.Pending;
    public string? ErrorMessage { get; set; }

    public bool HasFace { get; set; }
    public int FaceCount { get; set; }

    public DocumentCategory PredictedType { get; set; } = DocumentCategory.Unknown;
    public double Confidence { get; set; }
    public string ProbabilitiesJson { get; set; } = "{}";
    public string ExplainabilityJson { get; set; } = "{}";
    public string ExtractedFieldsJson { get; set; } = "{}";

    /// <summary>QR codes and barcodes found on the pages.</summary>
    public string CodesJson { get; set; } = "[]";

    /// <summary>Field values a person typed over the extracted ones. Kept apart because extraction reruns on every edit.</summary>
    public string FieldCorrectionsJson { get; set; } = "{}";

    public DocumentCategory? ConfirmedType { get; set; }
    public bool IsConfirmed { get; set; }
    public string ModelVersion { get; set; } = "v1";

    /// <summary>Null when that account was deleted; the document then stays with the folder's owner.</summary>
    public Guid? UploadedByUserId { get; set; }
    public User? UploadedByUser { get; set; }

    public Guid? LockedByUserId { get; set; }
    public User? LockedByUser { get; set; }
    public DateTime? LockAcquiredAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<DocumentPage> Pages { get; set; } = new List<DocumentPage>();
    public ICollection<OcrLine> Lines { get; set; } = new List<OcrLine>();
}
