using GlyphLedger.Domain.Entities;

namespace GlyphLedger.Infrastructure.Persistence;

/// <summary>The one place that decides who may see what: a folder's owner and the people they added.</summary>
public static class FolderAccess
{
    public static IQueryable<VirtualFolder> AccessibleTo(this IQueryable<VirtualFolder> folders, Guid userId) =>
        folders.Where(f => f.CreatedByUserId == userId || f.Members.Any(m => m.UserId == userId));

    public static IQueryable<Document> AccessibleTo(this IQueryable<Document> documents, Guid userId) =>
        documents.Where(d => d.Folder!.CreatedByUserId == userId || d.Folder.Members.Any(m => m.UserId == userId));

    public static IQueryable<OcrLine> AccessibleTo(this IQueryable<OcrLine> lines, Guid userId) =>
        lines.Where(l => l.Document!.Folder!.CreatedByUserId == userId
            || l.Document.Folder.Members.Any(m => m.UserId == userId));

    /// <summary>Unsure lines no person has looked at yet, in documents that are finished being read.</summary>
    public static IQueryable<OcrLine> AwaitingReview(this IQueryable<OcrLine> lines) =>
        lines.Where(l => !l.IsReviewed
            && l.Confidence < ReviewPolicy.ConfidenceThreshold
            && l.Document!.Status == DocumentStatus.Ready);
}
