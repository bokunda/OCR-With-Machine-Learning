using System.Net.Http.Json;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Documents;
using ClosedXML.Excel;

namespace GlyphLedger.Tests;

/// <summary>Codes, invoices, tables and custom fields.</summary>
public partial class DocumentsAndLockingTests
{
    [Fact]
    public async Task Codes_AreStoredWithTheirPlace_AndExported()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("codes", "codes@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Codes");
        var reading = Reading(("Račun", 0.99));
        harness.FakeAi.NextAnalyzeResult = reading with
        {
            Pages =
            [
                reading.Pages[0] with
                {
                    Codes =
                    [
                        new AiCodeResult(
                            "QR Code", "K:PR|R:1", "payment",
                            new Dictionary<string, string> { ["account"] = "160-1-54" }, ["account"],
                            new BoundingBoxDto(0.1, 0.2, 0.3, 0.4))
                    ]
                }
            ]
        };
        var response = await harness.UploadAsync(folder.Id, "bill.png", "image/png", ValidPngHeader);
        var doc = Assert.Single((await response.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions))!);

        var code = Assert.Single(doc.Codes);
        Assert.Equal((1, "payment", "K:PR|R:1"), (code.PageNumber, code.Kind, code.Text));
        Assert.Equal(new BoundingBoxDto(0.1, 0.2, 0.3, 0.4), code.Box);
        Assert.Equal("160-1-54", code.Fields["account"]);
        Assert.Equal(["account"], code.Problems);

        var markdown = await harness.Client.GetStringAsync($"/api/documents/{doc.Id}/export?format=md");
        Assert.Contains("- **QR Code, page 1:** K:PR|R:1", markdown);
        Assert.Contains("  - Account: 160-1-54", markdown);
    }

    [Fact]
    public async Task ConfirmingInvoice_ReadsItsFields_AndExportsThemAsRealValues()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("invoices", "invoices@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Invoices");
        var doc = await UploadReadingAsync(harness, folder.Id, ("Faktura 12/2026", 0.99));
        await harness.Client.PostAsync($"/api/documents/{doc.Id}/lock", null);

        harness.FakeAi.NextClassifyFields = new
        {
            issuer_name = "=Primer d.o.o.",
            invoice_number = "12/2026",
            issue_date = "2026-02-03",
            due_date = (string?)null,
            net_amount = "1000.00",
            total_amount = "1200.00"
        };
        var confirm = await harness.Client.PostAsJsonAsync(
            $"/api/documents/{doc.Id}/confirm-type", new { confirmedType = "Invoice" }, JsonOptions);
        var confirmed = (await confirm.Content.ReadFromJsonAsync<ConfirmTypeResponse>(JsonOptions))!.Document;

        Assert.Equal(DocumentCategory.Invoice, harness.FakeAi.LastClassifyRequest!.ConfirmedType);
        Assert.Equal("Faktura 12/2026", harness.FakeAi.LastClassifyRequest.Pages[0].Lines[0].Text);
        Assert.Equal("12/2026", confirmed.ExtractedFields.GetProperty("invoice_number").GetString());
        // What the model thought stays on record next to what the person said.
        Assert.Equal(DocumentCategory.IdCard, confirmed.PredictedType);

        await harness.Client.PutAsJsonAsync(
            $"/api/documents/{doc.Id}/fields",
            new { fields = new Dictionary<string, string> { ["total_amount"] = "1.250,50", ["due_date"] = "5. 3. 2026." } });

        await using var stream = await harness.Client.GetStreamAsync($"/api/folders/{folder.Id}/export?format=xlsx");
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        using var workbook = new XLWorkbook(copy);
        var sheet = workbook.Worksheet("Invoices");
        var headers = sheet.Row(1).CellsUsed().ToDictionary(c => c.GetString(), c => c.Address.ColumnNumber);
        IXLCell Cell(string header) => sheet.Cell(2, headers[header]);
        Assert.Equal("=Primer d.o.o.", Cell("Issuer").GetString());
        Assert.False(Cell("Issuer").HasFormula);
        Assert.Equal(new DateTime(2026, 2, 3), Cell("Issued").GetDateTime());
        Assert.Equal(new DateTime(2026, 3, 5), Cell("Due").GetDateTime());
        Assert.Equal(1000d, Cell("Net").GetDouble());
        Assert.Equal(1250.5d, Cell("Total").GetDouble());
        Assert.True(Cell("VAT").IsEmpty());
    }

    [Fact]
    public async Task Tables_FollowCorrections_AndExportAsRealNumbers()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("tables", "tables@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Tables");
        string[] texts = ["Naziv", "Cena", "Papir", "1.250,50", "=1+1", "1.000", "007", "12"];
        var reading = Reading(texts.Select(t => (t, 0.99)).ToArray());
        int[][][] rows = [[[0], [1]], [[2, 4], [3]], [[], [5]], [[6], [7]]];
        harness.FakeAi.NextAnalyzeResult = reading with
        {
            Pages = [reading.Pages[0] with { Tables = [new DocumentTableDto(new BoundingBoxDto(0, 0, 1, 1), rows)] }]
        };
        var response = await harness.UploadAsync(folder.Id, "list.png", "image/png", ValidPngHeader);
        var doc = Assert.Single((await response.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions))!);
        Assert.Equal([2, 4], Assert.Single(doc.Pages[0].Tables).Rows[1][0]);

        await harness.Client.PostAsync($"/api/documents/{doc.Id}/lock", null);
        var corrected = await harness.Client.PutAsJsonAsync(
            $"/api/documents/{doc.Id}/lines",
            new { lines = new[] { new { id = doc.Pages[0].Lines[2].Id, text = "=Papir" } } });
        corrected.EnsureSuccessStatusCode();

        var bytes = await harness.Client.GetByteArrayAsync($"/api/documents/{doc.Id}/export?format=xlsx");
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = Assert.Single(workbook.Worksheets);
        Assert.Equal("Table 1 (page 1)", sheet.Name);
        Assert.Equal("=Papir =1+1", sheet.Cell(2, 1).GetString());
        Assert.False(sheet.Cell(2, 1).HasFormula);
        Assert.Equal(1250.5d, sheet.Cell(2, 2).GetDouble());
        Assert.True(sheet.Cell(3, 1).IsEmpty());
        // One or a thousand? The paper does not say, so the text stays as it is; so do codes with leading zeros.
        Assert.Equal(XLDataType.Text, sheet.Cell(3, 2).DataType);
        Assert.Equal(XLDataType.Text, sheet.Cell(4, 1).DataType);
        Assert.Equal(12d, sheet.Cell(4, 2).GetDouble());

        var plain = await UploadReadingAsync(harness, folder.Id, ("no table", 0.99));
        var missing = await harness.Client.GetAsync($"/api/documents/{plain.Id}/export?format=xlsx");
        Assert.Equal(System.Net.HttpStatusCode.Conflict, missing.StatusCode);
    }

    [Theory]
    [InlineData("1234.50", 1234.5)]
    [InlineData("1.234,50", 1234.5)]
    [InlineData("1 234,50", 1234.5)]
    [InlineData("1,234.50", 1234.5)]
    [InlineData("12.000", 12000d)]
    [InlineData("12,5", 12.5)]
    [InlineData("-30,00", -30d)]
    [InlineData("oko 100", null)]
    [InlineData("", null)]
    public void TypedAmounts_AreUnderstood(string text, double? expected) =>
        Assert.Equal((decimal?)expected, DocumentExporter.ParseAmount(text));
}
