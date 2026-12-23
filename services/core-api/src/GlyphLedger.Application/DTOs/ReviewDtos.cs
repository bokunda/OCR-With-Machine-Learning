namespace GlyphLedger.Application.DTOs;

public record ReviewLineDto(
    Guid LineId,
    Guid DocumentId,
    string DocumentName,
    string FolderName,
    int PageNumber,
    int LineIndex,
    int PageWidth,
    int PageHeight,
    string ImageUrl,
    string Text,
    double Confidence,
    BoundingBoxDto Box);

public record ReviewQueueDto(int Total, IReadOnlyList<ReviewLineDto> Lines);

public record ReviewLineRequest(string Text);

/// <summary>How well the text was read, measured on lines a person has checked. Accuracy is null until there are any.</summary>
public record ReadingAccuracyDto(
    int CheckedLines,
    int CorrectedLines,
    double? CharacterAccuracy,
    int WaitingLines);

public record SearchMatchDto(Guid LineId, int PageNumber, int LineIndex, string Text);

public record SearchResultDto(
    Guid DocumentId,
    string DocumentName,
    string FolderName,
    IReadOnlyList<SearchMatchDto> Matches);
