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

    private static DocumentPageDto PageOf(params (string Text, double X, double Y)[] lines) => new(
        1, 1000, 1400, "", [],
        lines.Select((l, i) => new OcrLineItemDto(
            Guid.NewGuid(), 1, i, l.Text, l.Text, false, 1, l.X, l.Y, l.X + 0.012 * l.Text.Length, l.Y + 0.02)).ToList(),
        []);

    private static string? ReadCustom(DocumentPageDto page, CustomFieldType type, params string[] labels)
    {
        var folder = new VirtualFolder
        {
            CustomFields = [new CustomField { Id = Guid.NewGuid(), Name = "x", Labels = string.Join('\n', labels), Type = type }]
        };
        return Assert.Single(CustomFieldReader.Read(folder, [page], new Dictionary<string, string>())).Value;
    }

    [Theory]
    [InlineData("Broj ugovora: 12/2026", "broj ugovora", CustomFieldType.Text, "12/2026")]
    [InlineData("БРОЈ УГОВОРА: 12/2026", "Broj ugovora:", CustomFieldType.Text, "12/2026")]
    [InlineData("Đorđe Šćepanović", "djordje", CustomFieldType.Text, "Šćepanović")]
    [InlineData("Brojevi: 5", "Broj", CustomFieldType.Number, null)]
    [InlineData("Zakupnina (mesečno) 1.250,50 EUR", "zakupnina", CustomFieldType.Number, "1250.50")]
    [InlineData("Popust: -30", "Popust", CustomFieldType.Number, "-30")]
    [InlineData("Težina: 0,250 kg", "tezina", CustomFieldType.Number, "0.250")]
    [InlineData("Ugovor broj 12/2026", "Ugovor broj", CustomFieldType.Number, null)]
    [InlineData("Rok: 05.03.2026", "Rok", CustomFieldType.Number, null)]
    [InlineData("Rok: do 5. 3. 2026. godine", "Rok", CustomFieldType.Date, "2026-03-05")]
    [InlineData("Zaključen dana 12. marta 2026. godine", "zakljucen", CustomFieldType.Date, "2026-03-12")]
    [InlineData("Закључен 31. фебруара 2026", "zakljucen", CustomFieldType.Date, null)]
    [InlineData("Broj ugovora: ____", "Broj ugovora", CustomFieldType.Text, null)]
    public void CustomField_InTheLabelsLine(string text, string label, CustomFieldType type, string? expected) =>
        Assert.Equal(expected, ReadCustom(PageOf((text, 0.1, 0.1)), type, label));

    [Fact]
    public void CustomField_BesideOrBelowItsLabel()
    {
        var beside = PageOf(("Broj ugovora", 0.1, 0.1), ("77-A", 0.6, 0.102), ("Zakupac", 0.1, 0.13));
        Assert.Equal("77-A", ReadCustom(beside, CustomFieldType.Text, "broj ugovora"));
        var below = PageOf(("Broj ugovora", 0.1, 0.1), ("Datum:", 0.6, 0.1), ("77-A", 0.1, 0.13), ("1.2.2026", 0.6, 0.13));
        Assert.Equal("77-A", ReadCustom(below, CustomFieldType.Text, "broj ugovora"));
        Assert.Equal("2026-02-01", ReadCustom(below, CustomFieldType.Date, "datum"));

        // In a table's heading, the next column's heading is not the value.
        var table = PageOf(("Artikal", 0.1, 0.1), ("Cena", 0.5, 0.1), ("Papir", 0.1, 0.13), ("5,00", 0.5, 0.13));
        table = table with { Tables = [new DocumentTableDto(new BoundingBoxDto(0, 0, 1, 1), [[[0], [1]], [[2], [3]]])] };
        Assert.Equal("Papir", ReadCustom(table, CustomFieldType.Text, "artikal"));

        // A label with a colon is a better place than the same words inside a sentence.
        var sentence = PageOf(("Uz broj ugovora ide i aneks", 0.1, 0.1), ("Broj ugovora: 77-A", 0.1, 0.3));
        Assert.Equal("77-A", ReadCustom(sentence, CustomFieldType.Text, "nema ovoga", "broj ugovora"));
    }

    [Fact]
    public async Task CustomFields_WorkOnOldDocuments_CanBeCorrected_AndExported()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("fields", "fields@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Contracts");
        var doc = await UploadReadingAsync(harness, folder.Id, ("Zakupnina: 1.250,50", 0.99), ("Važi do: 5.3.2026.", 0.99));

        async Task<CustomFieldDto> AddAsync(string name, string type, params string[] labels)
        {
            var added = await harness.Client.PostAsJsonAsync($"/api/folders/{folder.Id}/fields", new { name, labels, type });
            added.EnsureSuccessStatusCode();
            return (await added.Content.ReadFromJsonAsync<CustomFieldDto>(JsonOptions))!;
        }

        var rent = await AddAsync("Rent", "Number", "zakupnina");
        await AddAsync("Važi do", "Date");
        var duplicate = await harness.Client.PostAsJsonAsync(
            $"/api/folders/{folder.Id}/fields", new { name = "vazi do", type = "Text" });
        Assert.Equal(System.Net.HttpStatusCode.Conflict, duplicate.StatusCode);
        var invalid = await harness.Client.PostAsJsonAsync(
            $"/api/folders/{folder.Id}/fields", new { name = "Bad", labels = new[] { "::" }, type = "Text" });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, invalid.StatusCode);

        var seen = (await harness.Client.GetFromJsonAsync<DocumentDetailDto>($"/api/documents/{doc.Id}", JsonOptions))!;
        Assert.Equal(["1250.50", "2026-03-05"], seen.CustomFields.Select(f => f.Value));

        await harness.Client.PostAsync($"/api/documents/{doc.Id}/lock", null);
        var corrected = await harness.Client.PutAsJsonAsync(
            $"/api/documents/{doc.Id}/fields",
            new { fields = new Dictionary<string, string?> { [$"custom:{rent.Id}"] = "1.300,00" } });
        corrected.EnsureSuccessStatusCode();
        var unknown = await harness.Client.PutAsJsonAsync(
            $"/api/documents/{doc.Id}/fields",
            new { fields = new Dictionary<string, string?> { [$"custom:{Guid.NewGuid()}"] = "1" } });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, unknown.StatusCode);

        var bytes = await harness.Client.GetByteArrayAsync($"/api/folders/{folder.Id}/export?format=xlsx");
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheet("Documents");
        Assert.Equal("Rent", sheet.Cell(1, 7).GetString());
        Assert.Equal(1300d, sheet.Cell(2, 7).GetDouble());
        Assert.Equal(new DateTime(2026, 3, 5), sheet.Cell(2, 8).GetDateTime());

        var folders = (await harness.Client.GetFromJsonAsync<List<FolderDto>>("/api/folders", JsonOptions))!;
        Assert.Equal(["Rent", "Važi do"], folders.Single(f => f.Id == folder.Id).CustomFields.Select(f => f.Name));
        var removed = await harness.Client.DeleteAsync($"/api/folders/{folder.Id}/fields/{rent.Id}");
        Assert.Equal(System.Net.HttpStatusCode.NoContent, removed.StatusCode);
    }

    [Fact]
    public async Task CustomFields_AreSeenByMembers_ButChangedOnlyByTheOwner()
    {
        await using var harness = await TestHarness.CreateAsync();
        var member = await harness.RegisterAndAuthenticateAsync("fieldmember", "fieldmember@glyphledger.local");
        await harness.RegisterAndAuthenticateAsync("fieldowner", "fieldowner@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Shared fields");
        var fields = $"/api/folders/{folder.Id}/fields";
        var added = await harness.Client.PostAsJsonAsync(fields, new { name = "Rok", type = "Date" });
        var field = (await added.Content.ReadFromJsonAsync<CustomFieldDto>(JsonOptions))!;
        (await harness.Client.PostAsJsonAsync(
            $"/api/folders/{folder.Id}/members", new { usernameOrEmail = "fieldmember" })).EnsureSuccessStatusCode();

        await harness.RegisterAndAuthenticateAsync("fieldstranger", "fieldstranger@glyphledger.local");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await harness.Client.DeleteAsync($"{fields}/{field.Id}")).StatusCode);

        harness.Client.DefaultRequestHeaders.Authorization = new("Bearer", member.AccessToken);
        var folders = (await harness.Client.GetFromJsonAsync<List<FolderDto>>("/api/folders", JsonOptions))!;
        Assert.Equal("Rok", Assert.Single(folders.Single(f => f.Id == folder.Id).CustomFields).Name);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await harness.Client.DeleteAsync($"{fields}/{field.Id}")).StatusCode);
    }

    [Fact]
    public async Task PageCorners_AreSuggested_AndNothingIsStored()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("corners", "corners@glyphledger.local");
        async Task<HttpResponseMessage> AskAsync(byte[] photo)
        {
            using var form = new MultipartFormDataContent();
            var part = new ByteArrayContent(photo);
            part.Headers.ContentType = new("image/jpeg");
            form.Add(part, "file", "blob");
            return await harness.Client.PostAsync("/api/documents/page-corners", form);
        }

        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0, 0, 0];
        var found = await (await AskAsync(jpeg)).Content.ReadFromJsonAsync<PageCornersDto>(JsonOptions);
        Assert.Equal([0.9, 0.1], found!.Corners![1]);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await AskAsync("%PDF-1.7 not a photo"u8.ToArray())).StatusCode);

        // The reader being away only means there is no suggestion.
        harness.FakeAi.ThrowOnAnalyze = true;
        var none = await (await AskAsync(jpeg)).Content.ReadFromJsonAsync<PageCornersDto>(JsonOptions);
        Assert.Null(none!.Corners);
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
