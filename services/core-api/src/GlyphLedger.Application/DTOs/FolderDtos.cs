using GlyphLedger.Domain.Entities;

namespace GlyphLedger.Application.DTOs;

public record CreateFolderRequest(string Name);

public record AddFolderMemberRequest(string UsernameOrEmail);

public record FolderMemberDto(Guid UserId, string Username);

public record CustomFieldDto(Guid Id, string Name, IReadOnlyList<string> Labels, CustomFieldType Type);

/// <summary>Without labels, the name itself is looked for.</summary>
public record SaveCustomFieldRequest(string Name, IReadOnlyList<string>? Labels, CustomFieldType Type);

public record FolderDto(
    Guid Id,
    string Name,
    string Slug,
    int DocumentCount,
    string CreatedByUsername,
    DateTime CreatedAtUtc,
    bool IsOwner,
    IReadOnlyList<FolderMemberDto> Members,
    IReadOnlyList<CustomFieldDto> CustomFields);
