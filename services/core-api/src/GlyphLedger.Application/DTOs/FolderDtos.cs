namespace GlyphLedger.Application.DTOs;

public record CreateFolderRequest(string Name);

public record FolderDto(
    Guid Id,
    string Name,
    string Slug,
    int DocumentCount,
    string CreatedByUsername,
    DateTime CreatedAtUtc);
