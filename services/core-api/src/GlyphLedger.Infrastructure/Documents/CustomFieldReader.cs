using System.Globalization;
using System.Text.RegularExpressions;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Persistence;

namespace GlyphLedger.Infrastructure.Documents;

/// <summary>
/// Finds the values of a folder's own fields next to their labels. It runs whenever a document is shown, so a new field
/// works on documents that were read before it existed, and follows every correction of the text.
/// </summary>
public sealed partial class CustomFieldReader
{
    private const string CorrectionPrefix = "custom:";

    private sealed record Line(OcrLineItemDto Source, string Folded)
    {
        public double Height => Source.Y2 - Source.Y1;
    }

    /// <summary>A label found in a line, with the text that follows it there. A lower rank is a better place.</summary>
    private sealed record Hit(Line Line, string Rest, int Rank);

    private readonly List<(DocumentPageDto Page, List<Line> Lines)> _pages;
    private readonly HashSet<string> _allLabels;

    private CustomFieldReader(IEnumerable<DocumentPageDto> pages, IEnumerable<CustomField> fields)
    {
        _pages = pages
            .Select(p => (p, p.Lines.Select(l => new Line(l, SearchNormalizer.Normalize(l.Text))).ToList()))
            .ToList();
        _allLabels = fields.SelectMany(FoldedLabels).ToHashSet();
    }

    /// <summary>The name a correction of this field is stored under.</summary>
    public static string CorrectionKey(Guid fieldId) => $"{CorrectionPrefix}{fieldId}";

    public static bool IsFieldOf(VirtualFolder? folder, string correctionKey) =>
        folder is not null && folder.CustomFields.Any(f => CorrectionKey(f.Id) == correctionKey);

    public static List<CustomFieldValueDto> Read(
        VirtualFolder? folder,
        IReadOnlyList<DocumentPageDto> pages,
        IReadOnlyDictionary<string, string> corrections)
    {
        if (folder is null || folder.CustomFields.Count == 0)
        {
            return [];
        }

        var reader = new CustomFieldReader(pages, folder.CustomFields);
        return folder.CustomFields
            .OrderBy(f => f.CreatedAtUtc)
            .Select(field =>
            {
                var isCorrected = corrections.TryGetValue(CorrectionKey(field.Id), out var correction);
                return new CustomFieldValueDto(
                    field.Id, field.Name, field.Type, isCorrected ? correction : reader.Find(field), isCorrected);
            })
            .ToList();
    }

    public static IEnumerable<string> SplitLabels(string labels) =>
        labels.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The label without the punctuation around it; empty when nothing is left to look for.</summary>
    public static string FoldLabel(string label) => SearchNormalizer.Normalize(label).Trim(' ', ':', '.', '-', '–', '=');

    private static IEnumerable<string> FoldedLabels(CustomField field) =>
        SplitLabels(field.Labels).Select(FoldLabel).Where(l => l.Length > 0);

    private string? Find(CustomField field)
    {
        var hits = new List<(Hit Hit, DocumentPageDto Page, List<Line> Lines)>();
        foreach (var label in FoldedLabels(field))
        {
            foreach (var (page, lines) in _pages)
            {
                hits.AddRange(lines.SelectMany(line => FindLabel(line, label)).Select(hit => (hit, page, lines)));
            }
        }

        return hits
            .OrderBy(h => h.Hit.Rank)
            .Select(h => Candidates(h.Hit, h.Page, h.Lines)
                .Select(text => ReadValue(text, field.Type))
                .FirstOrDefault(value => value is not null))
            .FirstOrDefault(value => value is not null);
    }

    private static IEnumerable<Hit> FindLabel(Line line, string label)
    {
        if (!line.Folded.Contains(label, StringComparison.Ordinal))
        {
            yield break;
        }

        // Folding changes lengths ("Ђ" becomes "dj"), so the end of the label is found in the original text.
        var text = line.Source.Text;
        for (var start = 0; start < text.Length; start++)
        {
            if (!char.IsLetterOrDigit(text[start]) || (start > 0 && char.IsLetterOrDigit(text[start - 1])))
            {
                continue;
            }

            for (var end = start + 1; end <= text.Length; end++)
            {
                if (end < text.Length && IsPartOfWord(text[end]) && IsPartOfWord(text[end - 1]))
                {
                    continue;
                }

                var folded = SearchNormalizer.Normalize(text[start..end]);
                if (folded.Length > label.Length)
                {
                    break;
                }

                if (folded == label)
                {
                    var after = text[end..].TrimStart(' ', '.', '\t');
                    yield return new Hit(line, Separators().Replace(text[end..], string.Empty).Trim(),
                        after.StartsWith(':') ? 0 : start == 0 ? 1 : 2);
                    break;
                }
            }
        }
    }

    private static bool IsPartOfWord(char c) =>
        char.IsLetterOrDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;

    /// <summary>Where the value may be: after the label, right of it, or below; under a table's heading, below first.</summary>
    private IEnumerable<string> Candidates(Hit hit, DocumentPageDto page, List<Line> lines)
    {
        if (hit.Rest.Length > 0)
        {
            yield return hit.Rest;
        }

        var right = RightOf(hit.Line, lines);
        var below = Below(hit.Line, lines);
        var isHeading = page.Tables.Any(t => t.Rows.Count > 1 && t.Rows[0].Any(c => c.Contains(hit.Line.Source.LineIndex)));
        foreach (var line in isHeading ? [below, right] : new[] { right, below })
        {
            if (line is not null && !IsLabel(line))
            {
                yield return line.Source.Text.Trim();
            }
        }
    }

    private bool IsLabel(Line line) =>
        line.Folded.EndsWith(':') || _allLabels.Contains(line.Folded.Trim(' ', ':', '.', '-', '–', '='));

    private static Line? RightOf(Line label, List<Line> lines) => lines
        .Where(l => l.Source.X1 >= label.Source.X2 - 0.005
            && Math.Min(l.Source.Y2, label.Source.Y2) - Math.Max(l.Source.Y1, label.Source.Y1)
                > 0.5 * Math.Min(l.Height, label.Height))
        .MinBy(l => l.Source.X1);

    private static Line? Below(Line label, List<Line> lines) => lines
        .Where(l => l.Source.Y1 > (label.Source.Y1 + label.Source.Y2) / 2
            && l.Source.Y1 - label.Source.Y2 < 2.5 * label.Height
            && Math.Min(l.Source.X2, label.Source.X2) > Math.Max(l.Source.X1, label.Source.X1))
        .MinBy(l => l.Source.Y1);

    private static string? ReadValue(string text, CustomFieldType type) => type switch
    {
        CustomFieldType.Number => Number().Match(text) is { Success: true } match
            ? DocumentExporter.ParseAmount(match.Value)?.ToString(CultureInfo.InvariantCulture)
            : null,
        CustomFieldType.Date => ReadDate(text)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => text.Any(char.IsLetterOrDigit) ? text : null
    };

    private static DateTime? ReadDate(string text)
    {
        var date = Date().Matches(text).Select(m => DocumentExporter.ParseDate(m.Value)).FirstOrDefault(d => d is not null);
        if (date is not null)
        {
            return date;
        }

        // "12. marta 2026", "12. март 2026", "12 March 2026"
        foreach (Match match in DateWithMonthName().Matches(SearchNormalizer.Normalize(text)))
        {
            var month = Array.FindIndex(Months, names => names.Contains(match.Groups[2].Value[..3])) + 1;
            var day = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var year = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            if (month > 0 && year > 0 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
            {
                return new DateTime(year, month, day);
            }
        }

        return null;
    }

    private static readonly string[][] Months =
    [
        ["jan"], ["feb"], ["mar"], ["apr"], ["maj", "may"], ["jun"], ["jul"], ["avg", "aug"], ["sep"], ["okt", "oct"],
        ["nov"], ["dec"]
    ];

    [GeneratedRegex(@"^(?:[\s:.=_|–—]|-(?!\d))+")]
    private static partial Regex Separators();

    /// <summary>A number on its own: not part of a word, a date or a mark such as "12/2026".</summary>
    [GeneratedRegex(@"(?<![\p{L}0-9.,/-])-?(?:[0-9]{1,3}(?:[ .,][0-9]{3})+(?:[.,][0-9]{1,2})?|[0-9]+(?:[.,][0-9]+)?)(?![0-9]|[.,/-] ?[0-9])")]
    private static partial Regex Number();

    [GeneratedRegex(@"(?<![0-9])(?:[0-9]{4}-[0-9]{2}-[0-9]{2}|[0-9]{1,2} ?([./-]) ?[0-9]{1,2} ?\1 ?[0-9]{4})(?![0-9])")]
    private static partial Regex Date();

    [GeneratedRegex(@"(?<![0-9])([0-9]{1,2})\.? ?([a-z]{3,9})\.? ([0-9]{4})(?![0-9])")]
    private static partial Regex DateWithMonthName();
}
