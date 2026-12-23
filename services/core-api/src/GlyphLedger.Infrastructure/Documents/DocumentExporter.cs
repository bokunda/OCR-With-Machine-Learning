using System.Globalization;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using GlyphLedger.Application.DTOs;

namespace GlyphLedger.Infrastructure.Documents;

public static class DocumentExporter
{
    private static readonly string[] FixedColumns = ["File", "Type", "Type confirmed", "Confidence", "Pages", "Added"];

    public static string ToPlainText(DocumentDetailDto detail) => string.Join(
        Environment.NewLine,
        detail.Pages
            .OrderBy(p => p.PageNumber)
            .SelectMany(p => p.Lines.OrderBy(l => l.LineIndex).Select(l => l.Text)));

    public static string ToMarkdown(DocumentDetailDto detail)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {detail.OriginalFileName}");
        sb.AppendLine();
        sb.AppendLine("## Metadata");
        sb.AppendLine($"- **Folder:** {detail.FolderName}");
        sb.AppendLine($"- **Predicted Type:** {detail.PredictedType} ({detail.Confidence:P1})");
        sb.AppendLine($"- **Confirmed Type:** {(detail.IsConfirmed && detail.ConfirmedType.HasValue ? detail.ConfirmedType.Value.ToString() : "Unconfirmed")}");
        sb.AppendLine($"- **Has Face:** {(detail.HasFace ? $"Yes ({detail.FaceCount})" : "No")}");
        sb.AppendLine($"- **Pages:** {detail.PageCount}");
        sb.AppendLine($"- **Language Hint:** {detail.LanguageHint}");
        sb.AppendLine($"- **Model Version:** {detail.ModelVersion}");
        sb.AppendLine();

        if (detail.ExtractedFields.ValueKind == JsonValueKind.Object)
        {
            var props = detail.ExtractedFields.EnumerateObject().ToList();
            if (props.Count > 0)
            {
                sb.AppendLine("## Extracted Fields");
                foreach (var prop in props)
                {
                    sb.AppendLine($"- **{prop.Name}:** {prop.Value}");
                }

                sb.AppendLine();
            }
        }

        if (detail.Codes.Count > 0)
        {
            sb.AppendLine("## Codes");
            foreach (var code in detail.Codes)
            {
                sb.AppendLine($"- **{code.Format}, page {code.PageNumber}:** {code.Text.ReplaceLineEndings(" ")}");
                foreach (var (name, value) in code.Fields)
                {
                    sb.AppendLine($"  - {HumanizeFieldName(name)}: {value}");
                }
            }

            sb.AppendLine();
        }

        sb.AppendLine("## OCR Text");
        foreach (var page in detail.Pages.OrderBy(p => p.PageNumber))
        {
            sb.AppendLine();
            sb.AppendLine($"### Page {page.PageNumber}");
            foreach (var line in page.Lines.OrderBy(l => l.LineIndex))
            {
                sb.AppendLine(line.Text);
            }
        }

        return sb.ToString();
    }

    /// <summary>One row per document, with a column for every field found in any of them.</summary>
    public static byte[] ToCsv(IReadOnlyList<DocumentDetailDto> documents)
    {
        var sb = new StringBuilder();
        foreach (var row in BuildTable(documents))
        {
            sb.AppendJoin(',', row.Select(cell => CsvCell(
                cell is DateTime date ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : Convert.ToString(cell, CultureInfo.InvariantCulture) ?? string.Empty,
                isText: cell is string)));
            sb.Append("\r\n");
        }

        // Excel needs the byte order mark to read the file as UTF-8.
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    public static byte[] ToXlsx(string folderName, IReadOnlyList<DocumentDetailDto> documents)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Documents");
        var rowNumber = 1;
        foreach (var row in BuildTable(documents))
        {
            for (var column = 0; column < row.Count; column++)
            {
                sheet.Cell(rowNumber, column + 1).Value = row[column] switch
                {
                    DateTime date => date.Date,
                    double number => number,
                    int number => number,
                    var other => TruncateForExcel(other as string ?? string.Empty)
                };
            }

            rowNumber++;
        }

        sheet.Row(1).Style.Font.Bold = true;
        sheet.SheetView.FreezeRows(1);
        sheet.Column(Array.IndexOf(FixedColumns, "Confidence") + 1).Style.NumberFormat.Format = "0.0%";
        sheet.Column(Array.IndexOf(FixedColumns, "Added") + 1).Style.DateFormat.Format = "yyyy-mm-dd";
        sheet.Columns().Width = 24;
        workbook.Properties.Title = folderName;

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static IEnumerable<IReadOnlyList<object>> BuildTable(IReadOnlyList<DocumentDetailDto> documents)
    {
        var fieldNames = documents
            .Where(d => d.ExtractedFields.ValueKind == JsonValueKind.Object)
            .SelectMany(d => d.ExtractedFields.EnumerateObject().Select(f => f.Name))
            .Distinct()
            .ToList();

        yield return [.. FixedColumns, .. fieldNames.Select(HumanizeFieldName)];
        foreach (var doc in documents)
        {
            yield return
            [
                doc.OriginalFileName,
                (doc.ConfirmedType ?? doc.PredictedType).ToString(),
                doc.IsConfirmed ? "yes" : "no",
                doc.Confidence,
                doc.PageCount,
                doc.CreatedAtUtc,
                .. fieldNames.Select(name =>
                    doc.ExtractedFields.ValueKind == JsonValueKind.Object
                    && doc.ExtractedFields.TryGetProperty(name, out var value)
                        ? FieldText(value)
                        : string.Empty)
            ];
        }
    }

    private static string HumanizeFieldName(string name)
    {
        var words = name.Replace('_', ' ');
        return words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];
    }

    private static string FieldText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Array => string.Join("; ", value.EnumerateArray().Select(FieldText)),
        JsonValueKind.Object when value.TryGetProperty("key", out var key) && value.TryGetProperty("value", out var v) =>
            $"{FieldText(key)}: {FieldText(v)}",
        JsonValueKind.Object => string.Join("; ", value.EnumerateObject().Select(p => $"{p.Name}: {FieldText(p.Value)}")),
        _ => value.GetRawText()
    };

    private static string CsvCell(string text, bool isText)
    {
        // Text from a scan must never run as a spreadsheet formula.
        if (isText && text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            text = "'" + text;
        }

        return text.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }

    private static string TruncateForExcel(string text) => text.Length <= 32_767 ? text : text[..32_767];
}
