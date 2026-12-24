using GlyphLedger.Api.Auth;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Controllers;

[Route("api/search")]
public sealed class SearchController(GlyphLedgerDbContext db, IDocumentLockTracker lockTracker)
    : ApiControllerBase(db, lockTracker)
{
    private const int MinQueryLength = 2;
    private const int MaxQueryLength = 200;
    private const int MaxLines = 200;
    private const int MaxDocumentsByName = 50;

    [HttpGet]
    [AllowApiKey]
    public async Task<ActionResult<IReadOnlyList<SearchResultDto>>> Search([FromQuery] string? q, CancellationToken ct)
    {
        var query = SearchNormalizer.Normalize(q);
        if (query.Length is < MinQueryLength or > MaxQueryLength)
        {
            return BadRequest(ApiErrors.SearchTooShort(MinQueryLength));
        }

        var lines = await Db.OcrLines
            .AsNoTracking()
            .AccessibleTo(CurrentUserId)
            .Where(l => l.SearchText.Contains(query))
            .OrderByDescending(l => l.Document!.CreatedAtUtc)
            .ThenBy(l => l.DocumentId)
            .ThenBy(l => l.PageNumber)
            .ThenBy(l => l.LineIndex)
            .Take(MaxLines)
            .Select(l => new
            {
                l.DocumentId,
                DocumentName = l.Document!.OriginalFileName,
                FolderName = l.Document.Folder!.Name,
                Match = new SearchMatchDto(l.Id, l.PageNumber, l.LineIndex, l.Text)
            })
            .ToListAsync(ct);

        var name = q!.Trim().ToLowerInvariant();
        var byName = await Db.Documents
            .AsNoTracking()
            .AccessibleTo(CurrentUserId)
            .Where(d => d.OriginalFileName.ToLower().Contains(name))
            .OrderByDescending(d => d.CreatedAtUtc)
            .Take(MaxDocumentsByName)
            .Select(d => new SearchResultDto(d.Id, d.OriginalFileName, d.Folder!.Name, new List<SearchMatchDto>()))
            .ToListAsync(ct);

        var byText = lines
            .GroupBy(l => (l.DocumentId, l.DocumentName, l.FolderName))
            .Select(g => new SearchResultDto(
                g.Key.DocumentId, g.Key.DocumentName, g.Key.FolderName, g.Select(l => l.Match).ToList()))
            .ToList();

        return Ok(byText.Concat(byName.ExceptBy(byText.Select(r => r.DocumentId), r => r.DocumentId)).ToList());
    }
}
