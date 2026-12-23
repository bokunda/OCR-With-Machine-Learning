using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Domain.Entities;

namespace GlyphLedger.Infrastructure.Documents;

public static partial class DocumentExporter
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

        if (detail.CustomFields.Count > 0)
        {
            sb.AppendLine("## Folder Fields");
            foreach (var field in detail.CustomFields)
            {
                sb.AppendLine($"- **{field.Name}:** {field.Value}");
            }

            sb.AppendLine();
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
                var cell = sheet.Cell(rowNumber, column + 1);
                if (row[column] is DateTime)
                {
                    cell.Style.DateFormat.Format = "yyyy-mm-dd";
                }

                cell.Value = row[column] switch
                {
                    DateTime date => date.Date,
                    double number => number,
                    decimal number => number,
                    int number => number,
                    var other => TruncateForExcel(other as string ?? string.Empty)
                };
            }

            rowNumber++;
        }

        sheet.Row(1).Style.Font.Bold = true;
        sheet.SheetView.FreezeRows(1);
        sheet.Column(Array.IndexOf(FixedColumns, "Confidence") + 1).Style.NumberFormat.Format = "0.0%";
        sheet.Columns().Width = 24;
        AddInvoicesSheet(workbook, documents);
        workbook.Properties.Title = folderName;

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>One sheet for every table in the document.</summary>
    public static byte[] ToTablesXlsx(DocumentDetailDto detail)
    {
        using var workbook = new XLWorkbook();
        foreach (var page in detail.Pages.OrderBy(p => p.PageNumber))
        {
            var texts = page.Lines.ToDictionary(l => l.LineIndex, l => l.Text);
            foreach (var table in page.Tables)
            {
                var sheet = workbook.AddWorksheet($"Table {workbook.Worksheets.Count + 1} (page {page.PageNumber})");
                for (var row = 0; row < table.Rows.Count; row++)
                {
                    for (var column = 0; column < table.Rows[row].Count; column++)
                    {
                        var text = string.Join(' ', table.Rows[row][column].Select(i => texts.GetValueOrDefault(i, string.Empty)));
                        var cell = sheet.Cell(row + 1, column + 1);
                        if (PlainNumber().IsMatch(text) && ParseAmount(text) is { } number)
                        {
                            cell.Value = number;
                            cell.Style.NumberFormat.Format = text.Contains(',') || text.Contains('.') ? "#,##0.00" : "0";
                        }
                        else if (text.Length > 0)
                        {
                            // Set as text, so that nothing from a scan ever runs as a formula.
                            cell.Value = TruncateForExcel(text);
                        }
                    }
                }

                sheet.Columns().AdjustToContents(8d, 60d);
            }
        }

        workbook.Properties.Title = detail.OriginalFileName;
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// Amounts with two decimals and short whole numbers. "1.000" may be one or a thousand, and "007" and long numbers
    /// are codes, so those stay text.
    /// </summary>
    [GeneratedRegex(@"^-?(?:\d{1,3}(?:[ .,]\d{3})+|\d+)[.,]\d{2}$|^-?(?:0|[1-9]\d{0,5})$")]
    private static partial Regex PlainNumber();

    private static readonly (string Header, string Field)[] InvoiceColumns =
    [
        ("Issuer", "issuer_name"),
        ("Issuer tax ID", "issuer_tax_id"),
        ("Buyer", "buyer_name"),
        ("Buyer tax ID", "buyer_tax_id"),
        ("Invoice number", "invoice_number"),
        ("Issued", "issue_date"),
        ("Due", "due_date"),
        ("Net", "net_amount"),
        ("VAT", "vat_amount"),
        ("Total", "total_amount"),
        ("Currency", "currency"),
        ("Account", "account"),
    ];

    /// <summary>Invoices on their own, with dates and amounts Excel can sort and add up.</summary>
    private static void AddInvoicesSheet(XLWorkbook workbook, IReadOnlyList<DocumentDetailDto> documents)
    {
        var invoices = documents
            .Where(d => (d.ConfirmedType ?? d.PredictedType) == DocumentCategory.Invoice
                && d.ExtractedFields.ValueKind == JsonValueKind.Object)
            .ToList();
        if (invoices.Count == 0)
        {
            return;
        }

        var sheet = workbook.AddWorksheet("Invoices");
        sheet.Cell(1, 1).Value = "File";
        for (var column = 0; column < InvoiceColumns.Length; column++)
        {
            var (header, field) = InvoiceColumns[column];
            sheet.Cell(1, column + 2).Value = header;
            for (var row = 0; row < invoices.Count; row++)
            {
                var text = invoices[row].ExtractedFields.TryGetProperty(field, out var value) ? FieldText(value) : string.Empty;
                sheet.Cell(row + 2, column + 2).Value =
                    field.EndsWith("_amount", StringComparison.Ordinal) && ParseAmount(text) is { } amount ? amount
                    : field.EndsWith("_date", StringComparison.Ordinal) && ParseDate(text) is { } date ? date
                    : text.Length > 0 ? TruncateForExcel(text) : Blank.Value;
            }

            if (field.EndsWith("_amount", StringComparison.Ordinal))
            {
                sheet.Column(column + 2).Style.NumberFormat.Format = "#,##0.00";
            }
            else if (field.EndsWith("_date", StringComparison.Ordinal))
            {
                sheet.Column(column + 2).Style.DateFormat.Format = "yyyy-mm-dd";
            }
        }

        for (var row = 0; row < invoices.Count; row++)
        {
            sheet.Cell(row + 2, 1).Value = invoices[row].OriginalFileName;
        }

        sheet.Row(1).Style.Font.Bold = true;
        sheet.SheetView.FreezeRows(1);
        sheet.Columns().Width = 20;
    }

    /// <summary>"1234.50" as extracted, or the way a person typed it: "1.234,50", "1 234,50", "1,234.50".</summary>
    public static decimal? ParseAmount(string text)
    {
        var compact = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        var lastSeparator = compact.LastIndexOfAny([',', '.']);
        // Three digits after the last separator are thousands: "12.000". Nothing starts with zero thousand: "0.250".
        var hasDecimals = lastSeparator >= 0
            && (compact.Length - lastSeparator - 1 != 3 || compact[..lastSeparator] is "0" or "-0");
        var whole = (hasDecimals ? compact[..lastSeparator] : compact).Replace(",", string.Empty).Replace(".", string.Empty);
        return decimal.TryParse(
            hasDecimals ? $"{whole}.{compact[(lastSeparator + 1)..]}" : whole,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out var amount)
            ? amount
            : null;
    }

    public static DateTime? ParseDate(string text) => DateTime.TryParseExact(
        string.Concat(text.Where(c => !char.IsWhiteSpace(c))).TrimEnd('.'),
        ["yyyy-MM-dd", "d.M.yyyy", "d/M/yyyy", "d-M-yyyy"],
        CultureInfo.InvariantCulture,
        DateTimeStyles.None,
        out var date)
        ? date
        : null;

    private static IEnumerable<IReadOnlyList<object>> BuildTable(IReadOnlyList<DocumentDetailDto> documents)
    {
        var fieldNames = documents
            .Where(d => d.ExtractedFields.ValueKind == JsonValueKind.Object)
            .SelectMany(d => d.ExtractedFields.EnumerateObject().Select(f => f.Name))
            .Distinct()
            .ToList();

        var customFields = documents.SelectMany(d => d.CustomFields).DistinctBy(f => f.Id).ToList();

        yield return
        [
            .. FixedColumns, .. customFields.Select(f => f.Name), .. fieldNames.Select(HumanizeFieldName)
        ];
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
                .. customFields.Select(f => CustomValue(doc.CustomFields.FirstOrDefault(v => v.Id == f.Id))),
                .. fieldNames.Select(name =>
                    doc.ExtractedFields.ValueKind == JsonValueKind.Object
                    && doc.ExtractedFields.TryGetProperty(name, out var value)
                        ? FieldText(value)
                        : string.Empty)
            ];
        }
    }

    /// <summary>What a person typed may not be a number or a date; then it stays text.</summary>
    private static object CustomValue(CustomFieldValueDto? field)
    {
        var text = field?.Value ?? string.Empty;
        return field?.Type switch
        {
            CustomFieldType.Number when ParseAmount(text) is { } number => number,
            CustomFieldType.Date when ParseDate(text) is { } date => date,
            _ => text
        };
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
