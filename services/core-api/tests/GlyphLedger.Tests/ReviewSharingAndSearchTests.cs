using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using GlyphLedger.Api.Background;
using GlyphLedger.Api.Hubs;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Documents;
using GlyphLedger.Infrastructure.Persistence;
using GlyphLedger.Infrastructure.Seeding;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace GlyphLedger.Tests;

public partial class DocumentsAndLockingTests
{
    private static AiAnalyzeResult Reading(params (string Text, double Confidence)[] lines) => new(
        PageCount: 1,
        Pages:
        [
            new AiPageResult(
                1, 800, 500, null,
                lines.Select((l, i) => new AiOcrLineResult(
                    i, l.Text, l.Confidence, new BoundingBoxDto(0.1, 0.1 * i, 0.5, 0.1 * i + 0.05))).ToList(),
                [])
        ],
        FullText: string.Join("\n", lines.Select(l => l.Text)),
        HasFace: true,
        FaceCount: 1,
        Classification: new AiClassificationResult(
            DocumentCategory.IdCard, 0.9, new Dictionary<string, double> { ["IdCard"] = 0.9 }, "v1", new ExplainabilityDto([], [])),
        ExtractedFields: JsonSerializer.SerializeToElement(new { full_name = (string?)null, dates_found = new[] { "=1+1", "x" } }),
        OcrEngineUsed: "rapidocr");

    private static async Task<DocumentDetailDto> UploadReadingAsync(TestHarness harness, Guid folderId, params (string, double)[] lines)
    {
        harness.FakeAi.NextAnalyzeResult = Reading(lines);
        var response = await harness.UploadAsync(folderId, "scan.png", "image/png", ValidPngHeader);
        return Assert.Single((await response.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions))!);
    }

    [Fact]
    public async Task Folders_ArePrivate_UntilShared_AndOnlyTheOwnerManagesThem()
    {
        await using var harness = await TestHarness.CreateAsync();
        var owner = await harness.RegisterAndAuthenticateAsync("owner", "owner@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Private");
        var doc = await UploadReadingAsync(harness, folder.Id, ("secret words", 0.5));
        var lineId = doc.Pages[0].Lines[0].Id;

        using var other = harness.CreateClient();
        var stranger = await harness.RegisterOnClientAsync(other, "stranger", "stranger@glyphledger.local");

        async Task AssertHiddenAsync()
        {
            Assert.Empty((await other.GetFromJsonAsync<List<FolderDto>>("/api/folders", JsonOptions))!);
            Assert.Empty((await other.GetFromJsonAsync<List<SearchResultDto>>("/api/search?q=secret", JsonOptions))!);
            Assert.Equal(0, (await other.GetFromJsonAsync<ReviewQueueDto>("/api/review", JsonOptions))!.Total);
            foreach (var path in new[]
            {
                $"/api/folders/{folder.Id}/documents", $"/api/folders/{folder.Id}/export", $"/api/documents/{doc.Id}",
                $"/api/documents/{doc.Id}/pages/1/image", $"/api/documents/{doc.Id}/export"
            })
            {
                Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);
            }

            foreach (var path in new[]
            {
                $"/api/documents/{doc.Id}/lock", $"/api/documents/{doc.Id}/unlock", $"/api/documents/{doc.Id}/reanalyze"
            })
            {
                Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync(path, null)).StatusCode);
            }

            Assert.Equal(HttpStatusCode.NotFound,
                (await other.PostAsJsonAsync($"/api/review/{lineId}", new ReviewLineRequest("x"))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync(
                $"/api/documents/{doc.Id}/lines", new UpdateDocumentLinesRequest([new UpdateLineItemDto(lineId, "x")]))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(
                $"/api/documents/{doc.Id}/confirm-type", new ConfirmDocumentTypeRequest(DocumentCategory.Form))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/documents/{doc.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/folders/{folder.Id}")).StatusCode);

            using var scope = harness.Services.CreateScope();
            var proxy = new TestHubProxy();
            var hub = new DocumentLockHub(
                harness.Services.GetRequiredService<IDocumentLockTracker>(),
                scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>())
            {
                Clients = proxy.Clients,
                Groups = proxy.Groups,
                Context = new FakeHubCallerContext("conn-x", stranger.User.Id, stranger.User.Username)
            };
            await Assert.ThrowsAsync<HubException>(() => hub.JoinDocument(doc.Id));
            await Assert.ThrowsAsync<HubException>(() => hub.AcquireLock(doc.Id));
        }

        await AssertHiddenAsync();

        // Two people may use the same folder name.
        var sameName = await other.PostAsJsonAsync("/api/folders", new CreateFolderRequest("Private"));
        Assert.Equal(HttpStatusCode.Created, sameName.StatusCode);
        var own = await sameName.Content.ReadFromJsonAsync<FolderDto>(JsonOptions);
        await other.DeleteAsync($"/api/folders/{own!.Id}");

        await harness.ShareAsync(folder.Id, "STRANGER@glyphledger.local");
        var shared = Assert.Single((await other.GetFromJsonAsync<List<FolderDto>>("/api/folders", JsonOptions))!);
        Assert.False(shared.IsOwner);
        Assert.Equal("stranger", Assert.Single(shared.Members).Username);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync($"/api/documents/{doc.Id}")).StatusCode);

        var members = $"/api/folders/{folder.Id}/members";
        Assert.Equal(HttpStatusCode.Forbidden,
            (await other.PostAsJsonAsync(members, new AddFolderMemberRequest("owner"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await harness.Client.PostAsJsonAsync(members, new AddFolderMemberRequest("stranger"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await harness.Client.PostAsJsonAsync(members, new AddFolderMemberRequest("nobody"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"{members}/{owner.User.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await other.DeleteAsync($"{members}/{stranger.User.Id}")).StatusCode);
        await AssertHiddenAsync();
    }

    [Fact]
    public async Task Review_ListsUnsureLinesWorstFirst_AndMeasuresAccuracyFromCorrections()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("reviewer", "reviewer@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Review");
        var doc = await UploadReadingAsync(harness, folder.Id, ("clear line", 0.99), ("abcdefghiX", 0.9), ("fine already", 0.4));

        var before = await harness.Client.GetFromJsonAsync<ReadingAccuracyDto>("/api/review/accuracy", JsonOptions);
        Assert.Equal(new ReadingAccuracyDto(0, 0, null, 2), before);

        var queue = await harness.Client.GetFromJsonAsync<ReviewQueueDto>("/api/review", JsonOptions);
        Assert.Equal(2, queue!.Total);
        Assert.Equal(["fine already", "abcdefghiX"], queue.Lines.Select(l => l.Text));
        Assert.Equal(800, queue.Lines[0].PageWidth);

        // The first line is right as it is, the second needs one letter.
        Assert.Equal(HttpStatusCode.NoContent, (await harness.Client.PostAsJsonAsync(
            $"/api/review/{queue.Lines[0].LineId}", new ReviewLineRequest("fine already"))).StatusCode);
        Assert.Null(harness.FakeAi.LastClassifyText);
        await harness.Client.PostAsJsonAsync($"/api/review/{queue.Lines[1].LineId}", new ReviewLineRequest("abcdefghij"));
        Assert.Contains("abcdefghij", harness.FakeAi.LastClassifyText);

        var after = await harness.Client.GetFromJsonAsync<ReadingAccuracyDto>("/api/review/accuracy", JsonOptions);
        Assert.Equal(2, after!.CheckedLines);
        Assert.Equal(1, after.CorrectedLines);
        Assert.Equal(0, after.WaitingLines);
        Assert.Equal(1 - 1 / 22.0, after.CharacterAccuracy!.Value, 6);

        var updated = await harness.Client.GetFromJsonAsync<DocumentDetailDto>($"/api/documents/{doc.Id}", JsonOptions);
        var corrected = updated!.Pages[0].Lines[1];
        Assert.Equal(("abcdefghij", "abcdefghiX", true), (corrected.Text, corrected.OriginalText, corrected.IsReviewed));
        var summary = Assert.Single((await harness.Client.GetFromJsonAsync<List<DocumentSummaryDto>>(
            $"/api/folders/{folder.Id}/documents", JsonOptions))!);
        Assert.Equal(0, summary.LinesToReview);
    }

    [Fact]
    public async Task Fields_CorrectionsSurviveTextEdits_CanBeUndone_AndListsAreRejected()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("fields", "fields@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Fields");
        var doc = await UploadReadingAsync(harness, folder.Id, ("JOHN", 0.99));
        var url = $"/api/documents/{doc.Id}/fields";

        async Task<HttpResponseMessage> PutAsync(string name, string? value) =>
            await harness.Client.PutAsJsonAsync(url, new UpdateFieldsRequest(new() { [name] = value }));

        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync("dates_found", "x")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync("unknown", "x")).StatusCode);

        var saved = await (await PutAsync("full_name", " John Doe ")).Content.ReadFromJsonAsync<DocumentDetailDto>(JsonOptions);
        Assert.Equal("John Doe", saved!.ExtractedFields.GetProperty("full_name").GetString());
        Assert.Equal(["full_name"], saved.CorrectedFields);

        await harness.Client.PostAsync($"/api/documents/{doc.Id}/reanalyze", null);
        var reread = await harness.WaitUntilReadAsync(doc.Id);
        Assert.Equal("John Doe", reread.ExtractedFields.GetProperty("full_name").GetString());

        var undone = await (await PutAsync("full_name", null)).Content.ReadFromJsonAsync<DocumentDetailDto>(JsonOptions);
        Assert.Equal(JsonValueKind.Null, undone!.ExtractedFields.GetProperty("full_name").ValueKind);
        Assert.Empty(undone.CorrectedFields);
    }

    [Theory]
    [InlineData("UZIVAJTE u")]
    [InlineData("уживајте у")]
    [InlineData("uživajte  u")]
    public async Task Search_IgnoresCaseAccentsAndScript(string query)
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("searcher", "searcher@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Search");
        await UploadReadingAsync(harness, folder.Id, ("nothing here", 0.99), ("Ponovo uživajte u hrani!", 0.99), ("100% sure", 0.99));

        async Task<List<SearchResultDto>> FindAsync(string q) => (await harness.Client.GetFromJsonAsync<List<SearchResultDto>>(
            $"/api/search?q={Uri.EscapeDataString(q)}", JsonOptions))!;

        var match = Assert.Single(Assert.Single(await FindAsync(query)).Matches);
        Assert.Equal((1, "Ponovo uživajte u hrani!"), (match.LineIndex, match.Text));

        Assert.Equal("100% sure", Assert.Single(Assert.Single(await FindAsync("0%")).Matches).Text);
        Assert.Empty(Assert.Single(await FindAsync("SCAN.p")).Matches);
        Assert.Equal(HttpStatusCode.BadRequest, (await harness.Client.GetAsync("/api/search?q=a")).StatusCode);
    }

    [Fact]
    public async Task FolderExport_WritesOneRowPerDocument_WithoutRunnableFormulas()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("exporter", "exporter@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Lične karte");
        await UploadReadingAsync(harness, folder.Id, ("JOHN", 0.99));

        var csvResponse = await harness.Client.GetAsync($"/api/folders/{folder.Id}/export?format=csv");
        Assert.Equal("Lične karte.csv", csvResponse.Content.Headers.ContentDisposition?.FileNameStar);
        var bytes = await csvResponse.Content.ReadAsByteArrayAsync();
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        var rows = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("File,Type,Type confirmed,Confidence,Pages,Added,Full name,Dates found", rows[0]);
        Assert.StartsWith("scan.png,IdCard,no,0.9,1,", rows[1]);
        Assert.EndsWith(",,'=1+1; x", rows[1]);

        var xlsx = await harness.Client.GetAsync($"/api/folders/{folder.Id}/export?format=xlsx");
        using var workbook = new XLWorkbook(await xlsx.Content.ReadAsStreamAsync());
        var sheet = workbook.Worksheet(1);
        Assert.Equal("scan.png", sheet.Cell(2, 1).GetString());
        Assert.Equal(0.9, sheet.Cell(2, 4).GetDouble());
        Assert.False(sheet.Cell(2, 8).HasFormula);
        Assert.Equal("=1+1; x", sheet.Cell(2, 8).GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await harness.Client.GetAsync($"/api/folders/{folder.Id}/export?format=pdf")).StatusCode);
    }

    [Fact]
    public async Task Login_IsRateLimited()
    {
        await using var harness = await TestHarness.CreateAsync();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
        {
            statuses.Add((await harness.Client.PostAsJsonAsync("/api/auth/login", new LoginRequest("nobody", "wrong"))).StatusCode);
        }

        Assert.All(statuses[..10], s => Assert.Equal(HttpStatusCode.Unauthorized, s));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[10]);
    }

    [Fact]
    public async Task Worker_PicksUpDocumentsLeftUnfinishedByARestart()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("restart", "restart@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Restart");
        var doc = await UploadReadingAsync(harness, folder.Id, ("before", 0.99));

        using (var scope = harness.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>().Documents
                .ExecuteUpdateAsync(set => set.SetProperty(d => d.Status, DocumentStatus.Processing));
        }

        var edit = await harness.Client.PutAsJsonAsync($"/api/documents/{doc.Id}/lines", new UpdateDocumentLinesRequest([]));
        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);

        harness.FakeAi.NextAnalyzeResult = Reading(("after", 0.99));
        using var worker = ActivatorUtilities.CreateInstance<DocumentProcessingWorker>(harness.Services);
        await worker.StartAsync(CancellationToken.None);
        Assert.Equal("after", (await harness.WaitUntilReadAsync(doc.Id)).Pages[0].Lines[0].Text);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task DemoReset_RemovesVisitorsWork_ButOnlyInTheDemoAccount_AndOnlyWhenDue()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("real_user", "real@glyphledger.local");
        await harness.CreateFolderAsync("Keep me");
        using var demo = harness.CreateClient();
        var demoAuth = await harness.RegisterOnClientAsync(demo, "demo", "demo@glyphledger.local");
        await demo.PostAsJsonAsync("/api/folders", new CreateFolderRequest("Visitor's folder"));

        async Task<List<string>> ResetAsync(TimeSpan maxAge)
        {
            using var scope = harness.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<DemoDataSeeder>().ResetIfOlderThanAsync(maxAge, CancellationToken.None);
            return await scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>().Folders
                .OrderBy(f => f.Name).Select(f => f.Name).ToListAsync();
        }

        Assert.Equal(["Keep me", "Sample Documents"], await ResetAsync(TimeSpan.FromHours(24)));
        Assert.Equal([demoAuth.User.Id.ToString()], harness.FakeAi.RemovedSampleSources);

        await demo.PostAsJsonAsync("/api/folders", new CreateFolderRequest("Another"));
        Assert.Contains("Another", await ResetAsync(TimeSpan.FromHours(24)));
        Assert.DoesNotContain("Another", await ResetAsync(TimeSpan.Zero));
    }

    [Fact]
    public async Task Database_CreatedBeforeMigrations_IsUpgradedInPlace()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"glyphledger-legacy-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<SqliteGlyphLedgerDbContext>().UseSqlite($"Data Source={dbPath}").Options;
            await using (var db = new SqliteGlyphLedgerDbContext(options))
            {
                // What EnsureCreated used to leave behind: the first schema and no migration history.
                await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().First());
                await db.Database.ExecuteSqlRawAsync("""
                    DROP TABLE "__EFMigrationsHistory";
                    INSERT INTO "Users" VALUES ('11111111-1111-1111-1111-111111111111','old','old@x.y','','','hash','2026-01-01');
                    """.Replace("VALUES", "(\"Id\",\"Username\",\"Email\",\"FirstName\",\"LastName\",\"PasswordHash\",\"CreatedAtUtc\") VALUES"));
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "Folders" ("Id","Name","Slug","CreatedByUserId","CreatedAtUtc")
                    VALUES ('22222222-2222-2222-2222-222222222222','F','f','11111111-1111-1111-1111-111111111111','2026-01-01');
                    INSERT INTO "Documents" ("Id","FolderId","OriginalFileName","StoredFilePath","MimeType","FileSizeBytes","PageCount",
                        "LanguageHint","Status","HasFace","FaceCount","PredictedType","Confidence","ProbabilitiesJson","ExplainabilityJson",
                        "ExtractedFieldsJson","IsConfirmed","ModelVersion","UploadedByUserId","CreatedAtUtc","UpdatedAtUtc")
                    VALUES ('33333333-3333-3333-3333-333333333333','22222222-2222-2222-2222-222222222222','a.png','p','image/png',1,1,
                        'auto','Ready',0,0,'Form',0.9,'{{}}','{{}}','{{}}',0,'v1','11111111-1111-1111-1111-111111111111','2026-01-01','2026-01-01');
                    INSERT INTO "OcrLines" ("Id","DocumentId","PageNumber","LineIndex","Text","Confidence","X1","Y1","X2","Y2")
                    VALUES ('44444444-4444-4444-4444-444444444444','33333333-3333-3333-3333-333333333333',1,0,'Šuma',0.9,0,0,1,1);
                    """);
            }

            await using (var db = new SqliteGlyphLedgerDbContext(options))
            {
                await DatabaseInitializer.MigrateAsync(db, CancellationToken.None);
                await DatabaseInitializer.MigrateAsync(db, CancellationToken.None);
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                var line = await db.OcrLines.SingleAsync();
                Assert.Equal(("Šuma", "Šuma", "suma"), (line.Text, line.OriginalText, line.SearchText));
                Assert.Equal("{}", (await db.Documents.SingleAsync()).FieldCorrectionsJson);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDeleteFile(dbPath);
        }
    }

    [Theory]
    [InlineData("", "", 0)]
    [InlineData("", "abc", 3)]
    [InlineData("kitten", "sitting", 3)]
    [InlineData("MaxModica", "MaxMedica", 1)]
    public void EditDistance_CountsSingleCharacterEdits(string a, string b, int expected) =>
        Assert.Equal(expected, ReadingAccuracy.EditDistance(a, b));
}
