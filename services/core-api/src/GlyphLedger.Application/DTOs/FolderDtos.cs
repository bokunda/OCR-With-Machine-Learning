namespace GlyphLedger.Application.DTOs;

public record CreateFolderRequest(string Name);

public record AddFolderMemberRequest(string UsernameOrEmail);

public record FolderMemberDto(Guid UserId, string Username);

public record FolderDto(
    Guid Id,
    string Name,
    string Slug,
    int DocumentCount,
    string CreatedByUsername,
    DateTime CreatedAtUtc,
    bool IsOwner,
    IReadOnlyList<FolderMemberDto> Members);
