using System.Net.Http.Json;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;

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
}
