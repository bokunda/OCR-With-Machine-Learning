using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GlyphLedger.Api.Hubs;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Ai;
using GlyphLedger.Infrastructure.Collaboration;
using GlyphLedger.Infrastructure.Persistence;
using GlyphLedger.Infrastructure.Seeding;
using GlyphLedger.Infrastructure.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GlyphLedger.Tests;

public partial class DocumentsAndLockingTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly byte[] ValidPngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
    private static readonly byte[] ValidPdfHeader = "%PDF-1.7\n1 0 obj\n<<>>\nendobj\n"u8.ToArray();

    [Fact]
    public async Task Upload_SpoofedMZExeAsPng_Empty_InvalidExt_AndOversized_Return400()
    {
        await using var harness = await TestHarness.CreateAsync();
        var auth = await harness.RegisterAndAuthenticateAsync("upload_val", "val@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Validation");

        // 1. Spoofed MZ executable bytes with .png extension -> 400
        var mzBytes = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00 };
        var spoofResp = await harness.UploadAsync(folder.Id, "malware.png", "image/png", mzBytes);
        Assert.Equal(HttpStatusCode.BadRequest, spoofResp.StatusCode);

        // 2. Empty file -> 400
        var emptyResp = await harness.UploadAsync(folder.Id, "empty.png", "image/png", []);
        Assert.Equal(HttpStatusCode.BadRequest, emptyResp.StatusCode);

        // 3. Disallowed extension -> 400
        var extResp = await harness.UploadAsync(folder.Id, "script.exe", "application/octet-stream", mzBytes);
        Assert.Equal(HttpStatusCode.BadRequest, extResp.StatusCode);

        // 4. Oversized (> 20 MB = 20_971_520 bytes) -> 400
        var oversized = new byte[20_971_521];
        ValidPngHeader.CopyTo(oversized, 0);
        var bigResp = await harness.UploadAsync(folder.Id, "huge.png", "image/png", oversized);
        Assert.Equal(HttpStatusCode.BadRequest, bigResp.StatusCode);

        // Ensure nothing was persisted
        using var scope = harness.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
        Assert.Equal(0, await db.Documents.CountAsync());
        Assert.Empty(Directory.GetFiles(harness.StorageRoot, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Upload_ValidPng_PersistsPagesLinesFacesClassification_AndStreamsImage()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("reviewer1", "rev1@glyphledger.local");
        var folder = await harness.CreateFolderAsync("IDs");

        harness.FakeAi.NextAnalyzeResult = new AiAnalyzeResult(
            PageCount: 1,
            Pages:
            [
                new AiPageResult(
                    PageNumber: 1,
                    Width: 800,
                    Height: 500,
                    RenderedPngBase64: null,
                    Lines:
                    [
                        new AiOcrLineResult(0, "DRIVER LICENSE", 0.99, new BoundingBoxDto(0.1, 0.1, 0.5, 0.18)),
                        new AiOcrLineResult(1, "JOHN DOE", 0.96, new BoundingBoxDto(0.1, 0.22, 0.45, 0.30))
                    ],
                    Faces: [new BoundingBoxDto(0.05, 0.2, 0.28, 0.7)])
            ],
            FullText: "DRIVER LICENSE\nJOHN DOE",
            HasFace: true,
            FaceCount: 1,
            Classification: new AiClassificationResult(
                DocumentCategory.IdCard,
                0.94,
                new Dictionary<string, double> { ["IdCard"] = 0.94, ["Document"] = 0.03, ["Form"] = 0.03 },
                "v1",
                new ExplainabilityDto(["driver", "license"], ["Face detected (+IdCard prior)"])),
            ExtractedFields: JsonSerializer.SerializeToElement(new { full_name = "JOHN DOE" }),
            OcrEngineUsed: "rapidocr");

        var uploadResp = await harness.UploadAsync(folder.Id, "license.png", "image/png", ValidPngHeader, "en");
        Assert.Equal(HttpStatusCode.Created, uploadResp.StatusCode);

        var uploaded = await uploadResp.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions);
        Assert.NotNull(uploaded);
        var doc = Assert.Single(uploaded!);
        Assert.Equal(DocumentCategory.IdCard, doc.PredictedType);
        Assert.True(doc.HasFace);
        Assert.Equal(1, doc.FaceCount);
        Assert.Equal(DocumentStatus.Ready, doc.Status);
        var page = Assert.Single(doc.Pages);
        Assert.Single(page.FaceBoxes);
        Assert.Equal(2, page.Lines.Count);
        Assert.Equal($"/api/documents/{doc.Id}/pages/1/image", page.ImageUrl);

        // List folder documents
        var listResp = await harness.Client.GetAsync($"/api/folders/{folder.Id}/documents");
        Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
        var summaries = await listResp.Content.ReadFromJsonAsync<List<DocumentSummaryDto>>(JsonOptions);
        Assert.NotNull(summaries);
        var summary = Assert.Single(summaries!);
        Assert.Equal(doc.Id, summary.Id);
        Assert.Equal(DocumentCategory.IdCard, summary.PredictedType);

        // Get document detail
        var detailResp = await harness.Client.GetAsync($"/api/documents/{doc.Id}");
        Assert.Equal(HttpStatusCode.OK, detailResp.StatusCode);

        // Stream page image
        var imgResp = await harness.Client.GetAsync(page.ImageUrl);
        Assert.Equal(HttpStatusCode.OK, imgResp.StatusCode);
        Assert.Equal("image/png", imgResp.Content.Headers.ContentType?.MediaType);
        var imgBytes = await imgResp.Content.ReadAsByteArrayAsync();
        Assert.Equal(ValidPngHeader, imgBytes);
    }

    [Fact]
    public async Task Upload_PdfWithRenderedPngBase64_SavesAndStreamsRenderedPng()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("pdf_user", "pdf@glyphledger.local");
        var folder = await harness.CreateFolderAsync("PDFs");

        var renderedPng = ValidPngHeader.Concat("RENDERED_PAGE_1"u8.ToArray()).ToArray();
        harness.FakeAi.NextAnalyzeResult = new AiAnalyzeResult(
            PageCount: 1,
            Pages:
            [
                new AiPageResult(
                    PageNumber: 1,
                    Width: 1000,
                    Height: 1400,
                    RenderedPngBase64: Convert.ToBase64String(renderedPng),
                    Lines: [new AiOcrLineResult(0, "Application Form", 0.95, new BoundingBoxDto(0.1, 0.1, 0.5, 0.15))],
                    Faces: [])
            ],
            FullText: "Application Form",
            HasFace: false,
            FaceCount: 0,
            Classification: new AiClassificationResult(
                DocumentCategory.Form,
                0.91,
                new Dictionary<string, double> { ["Form"] = 0.91, ["Document"] = 0.06, ["IdCard"] = 0.03 },
                "v1",
                new ExplainabilityDto(["application", "form"], [])),
            ExtractedFields: JsonSerializer.SerializeToElement(new { }),
            OcrEngineUsed: "rapidocr");

        var uploadResp = await harness.UploadAsync(folder.Id, "form.pdf", "application/pdf", ValidPdfHeader);
        Assert.Equal(HttpStatusCode.Created, uploadResp.StatusCode);

        var uploaded = await uploadResp.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions);
        var doc = Assert.Single(uploaded!);

        var imgResp = await harness.Client.GetAsync($"/api/documents/{doc.Id}/pages/1/image");
        Assert.Equal(HttpStatusCode.OK, imgResp.StatusCode);
        Assert.Equal("image/png", imgResp.Content.Headers.ContentType?.MediaType);
        Assert.Equal(renderedPng, await imgResp.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Locking_UserALocks_UserBGets409OnPutLines_ThenUnlockAndHubDisconnectAllowUserB()
    {
        await using var harness = await TestHarness.CreateAsync();
        var userA = await harness.RegisterAndAuthenticateAsync("user_a", "a@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Shared");

        var uploadResp = await harness.UploadAsync(folder.Id, "doc.png", "image/png", ValidPngHeader);
        Assert.Equal(HttpStatusCode.Created, uploadResp.StatusCode);
        var doc = Assert.Single((await uploadResp.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions))!);
        var lineId = doc.Pages[0].Lines[0].Id;

        using var clientB = harness.CreateClient();
        var userB = await harness.RegisterOnClientAsync(clientB, "user_b", "b@glyphledger.local");
        await harness.ShareAsync(folder.Id, "user_b");

        // User A locks document via REST
        var lockAResp = await harness.Client.PostAsync($"/api/documents/{doc.Id}/lock", null);
        Assert.Equal(HttpStatusCode.OK, lockAResp.StatusCode);
        var lockStateA = await lockAResp.Content.ReadFromJsonAsync<LockStateDto>(JsonOptions);
        Assert.NotNull(lockStateA);
        Assert.True(lockStateA!.IsLocked);
        Assert.Equal(userA.User.Id, lockStateA.LockedByUserId);

        // User B tries PUT /lines -> 409 Conflict
        var putBBlocked = await clientB.PutAsJsonAsync(
            $"/api/documents/{doc.Id}/lines",
            new UpdateDocumentLinesRequest([new UpdateLineItemDto(lineId, "Hijacked")]));
        Assert.Equal(HttpStatusCode.Conflict, putBBlocked.StatusCode);

        // User B tries POST /lock -> 409 Conflict
        var lockBBlocked = await clientB.PostAsync($"/api/documents/{doc.Id}/lock", null);
        Assert.Equal(HttpStatusCode.Conflict, lockBBlocked.StatusCode);

        // User A unlocks -> 200 OK
        var unlockAResp = await harness.Client.PostAsync($"/api/documents/{doc.Id}/unlock", null);
        Assert.Equal(HttpStatusCode.OK, unlockAResp.StatusCode);

        // User B edits -> 200 OK
        var putBOk = await clientB.PutAsJsonAsync(
            $"/api/documents/{doc.Id}/lines",
            new UpdateDocumentLinesRequest([new UpdateLineItemDto(lineId, "Updated by B")]));
        Assert.Equal(HttpStatusCode.OK, putBOk.StatusCode);

        // Now verify SignalR Hub join, lock, and OnDisconnectedAsync releases lock cleanly
        var lockTracker = harness.Services.GetRequiredService<IDocumentLockTracker>();
        var hubProxy = new TestHubProxy();
        using var scope = harness.Services.CreateScope();
        var hubDb = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
        var hub = new DocumentLockHub(lockTracker, hubDb)
        {
            Clients = hubProxy.Clients,
            Groups = hubProxy.Groups,
            Context = new FakeHubCallerContext("conn-user-a", userA.User.Id, userA.User.Username)
        };

        await hub.JoinDocument(doc.Id);
        var hubLockState = await hub.AcquireLock(doc.Id);
        Assert.True(hubLockState.IsLocked);
        Assert.Equal(userA.User.Id, hubLockState.LockedByUserId);
        Assert.Contains(hubProxy.GroupMessages, m => m.Method == "PresenceUpdated");
        Assert.Contains(hubProxy.GroupMessages, m => m.Method == "LockUpdated");

        // User B blocked while Hub lock active
        var putBBlockedAgain = await clientB.PutAsJsonAsync(
            $"/api/documents/{doc.Id}/lines",
            new UpdateDocumentLinesRequest([new UpdateLineItemDto(lineId, "Blocked again")]));
        Assert.Equal(HttpStatusCode.Conflict, putBBlockedAgain.StatusCode);

        // User A disconnects from SignalR -> lock automatically released
        await hub.OnDisconnectedAsync(null);
        Assert.False(lockTracker.GetLockState(doc.Id).IsLocked);

        // User B can now edit -> 200 OK
        var putBAfterDisconnect = await clientB.PutAsJsonAsync(
            $"/api/documents/{doc.Id}/lines",
            new UpdateDocumentLinesRequest([new UpdateLineItemDto(lineId, "Updated after disconnect")]));
        Assert.Equal(HttpStatusCode.OK, putBAfterDisconnect.StatusCode);
    }

    [Fact]
    public async Task PutLines_PreservesLiteralHtmlText_AndRetainsHasFaceOnReclassify()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("html_user", "html@glyphledger.local");
        var folder = await harness.CreateFolderAsync("LiteralText");

        harness.FakeAi.NextAnalyzeResult = new AiAnalyzeResult(
            PageCount: 1,
            Pages:
            [
                new AiPageResult(
                    1, 600, 400, null,
                    [new AiOcrLineResult(0, "ORIGINAL", 0.95, new BoundingBoxDto(0.1, 0.1, 0.4, 0.2))],
                    [new BoundingBoxDto(0.05, 0.2, 0.25, 0.6)])
            ],
            FullText: "ORIGINAL",
            HasFace: true,
            FaceCount: 1,
            Classification: new AiClassificationResult(
                DocumentCategory.IdCard,
                0.92,
                new Dictionary<string, double> { ["IdCard"] = 0.92, ["Document"] = 0.05, ["Form"] = 0.03 },
                "v1",
                new ExplainabilityDto(["original"], ["Face detected"])),
            ExtractedFields: JsonSerializer.SerializeToElement(new { }),
            OcrEngineUsed: "rapidocr");

        var uploadResp = await harness.UploadAsync(folder.Id, "id.png", "image/png", ValidPngHeader);
        var doc = Assert.Single((await uploadResp.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions))!);
        var lineId = doc.Pages[0].Lines[0].Id;

        const string literalHtml = "<span>JOHN DOE</span> & <script>alert(1)</script>";
        var putResp = await harness.Client.PutAsJsonAsync(
            $"/api/documents/{doc.Id}/lines",
            new UpdateDocumentLinesRequest([new UpdateLineItemDto(lineId, literalHtml)]));

        Assert.Equal(HttpStatusCode.OK, putResp.StatusCode);
        var updated = await putResp.Content.ReadFromJsonAsync<DocumentDetailDto>(JsonOptions);
        Assert.NotNull(updated);
        Assert.Equal(literalHtml, updated!.Pages[0].Lines[0].Text);
        Assert.True(updated.HasFace);
        Assert.True(harness.FakeAi.LastClassifyHasFace);
        Assert.Equal(literalHtml, harness.FakeAi.LastClassifyText);
    }

    [Fact]
    public async Task ConfirmType_UpdatesDbAndCallsActiveLearning_RejectsUnknown()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("al_user", "al@glyphledger.local");
        var folder = await harness.CreateFolderAsync("ActiveLearning");

        var uploadResp = await harness.UploadAsync(folder.Id, "card.png", "image/png", ValidPngHeader);
        var doc = Assert.Single((await uploadResp.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions))!);

        // Unknown -> 400 Bad Request
        var badConfirm = await harness.Client.PostAsJsonAsync(
            $"/api/documents/{doc.Id}/confirm-type",
            new ConfirmDocumentTypeRequest(DocumentCategory.Unknown));
        Assert.Equal(HttpStatusCode.BadRequest, badConfirm.StatusCode);

        // Form -> 200 OK
        var okConfirm = await harness.Client.PostAsJsonAsync(
            $"/api/documents/{doc.Id}/confirm-type",
            new ConfirmDocumentTypeRequest(DocumentCategory.Form));
        Assert.Equal(HttpStatusCode.OK, okConfirm.StatusCode);

        var result = await okConfirm.Content.ReadFromJsonAsync<ConfirmTypeResponse>(JsonOptions);
        Assert.NotNull(result);
        Assert.True(result!.Document.IsConfirmed);
        Assert.Equal(DocumentCategory.Form, result.Document.ConfirmedType);
        Assert.True(result.ActiveLearning.Accepted);
        Assert.Equal(DocumentCategory.Form, harness.FakeAi.LastActiveLearningCategory);
        Assert.Equal(doc.HasFace, harness.FakeAi.LastActiveLearningHasFace);
    }

    [Fact]
    public async Task Export_MarkdownJsonTxt_ReturnsValidDownloads_AndRejectsInvalidFormat()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("exp_user", "exp@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Exports");

        var uploadResp = await harness.UploadAsync(folder.Id, "invoice-2026.png", "image/png", ValidPngHeader);
        var doc = Assert.Single((await uploadResp.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions))!);

        var jsonResp = await harness.Client.GetAsync($"/api/documents/{doc.Id}/export?format=json");
        Assert.Equal(HttpStatusCode.OK, jsonResp.StatusCode);
        Assert.Equal("application/json", jsonResp.Content.Headers.ContentType?.MediaType);
        Assert.Equal("invoice-2026.json", jsonResp.Content.Headers.ContentDisposition?.FileNameStar ?? jsonResp.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var exportedJson = await jsonResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(exportedJson.TryGetProperty("predictedType", out var predProp));
        Assert.Equal("IdCard", predProp.GetString());

        var mdResp = await harness.Client.GetAsync($"/api/documents/{doc.Id}/export?format=md");
        Assert.Equal(HttpStatusCode.OK, mdResp.StatusCode);
        Assert.Equal("text/markdown", mdResp.Content.Headers.ContentType?.MediaType);
        Assert.Equal("invoice-2026.md", mdResp.Content.Headers.ContentDisposition?.FileNameStar ?? mdResp.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var mdText = await mdResp.Content.ReadAsStringAsync();
        Assert.Contains("invoice-2026.png", mdText);
        Assert.Contains("DRIVER LICENSE", mdText);

        var txtResp = await harness.Client.GetAsync($"/api/documents/{doc.Id}/export?format=txt");
        Assert.Equal(HttpStatusCode.OK, txtResp.StatusCode);
        Assert.Equal("text/plain", txtResp.Content.Headers.ContentType?.MediaType);
        Assert.Equal("invoice-2026.txt", txtResp.Content.Headers.ContentDisposition?.FileNameStar ?? txtResp.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var txtText = await txtResp.Content.ReadAsStringAsync();
        Assert.Contains("DRIVER LICENSE", txtText);

        var badFormat = await harness.Client.GetAsync($"/api/documents/{doc.Id}/export?format=xml");
        Assert.Equal(HttpStatusCode.BadRequest, badFormat.StatusCode);
    }

    [Fact]
    public async Task Reanalyze_UpdatesLinesAndClassification_WhilePreservingConfirmedType()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("rean_user", "rean@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Reanalyze");

        var uploadResp = await harness.UploadAsync(folder.Id, "doc.png", "image/png", ValidPngHeader);
        var doc = Assert.Single((await uploadResp.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions))!);

        await harness.Client.PostAsJsonAsync(
            $"/api/documents/{doc.Id}/confirm-type",
            new ConfirmDocumentTypeRequest(DocumentCategory.Form));

        harness.FakeAi.NextAnalyzeResult = new AiAnalyzeResult(
            PageCount: 1,
            Pages:
            [
                new AiPageResult(1, 800, 500, null,
                    [new AiOcrLineResult(0, "REANALYZED TEXT", 0.97, new BoundingBoxDto(0.1, 0.1, 0.6, 0.2))],
                    [])
            ],
            FullText: "REANALYZED TEXT",
            HasFace: false,
            FaceCount: 0,
            Classification: new AiClassificationResult(
                DocumentCategory.Document,
                0.88,
                new Dictionary<string, double> { ["Document"] = 0.88, ["Form"] = 0.08, ["IdCard"] = 0.04 },
                "v2",
                new ExplainabilityDto(["reanalyzed"], [])),
            ExtractedFields: JsonSerializer.SerializeToElement(new { }),
            OcrEngineUsed: "tesseract");

        var reanResp = await harness.Client.PostAsJsonAsync($"/api/documents/{doc.Id}/reanalyze", new ReanalyzeDocumentRequest("srp"));
        Assert.Equal(HttpStatusCode.Accepted, reanResp.StatusCode);
        var queued = await reanResp.Content.ReadFromJsonAsync<DocumentDetailDto>(JsonOptions);
        Assert.Equal(DocumentStatus.Pending, queued!.Status);
        Assert.Equal("DRIVER LICENSE", queued.Pages[0].Lines[0].Text);

        var reanalyzed = await harness.WaitUntilReadAsync(doc.Id);
        Assert.Equal("REANALYZED TEXT", reanalyzed.Pages[0].Lines[0].Text);
        Assert.Equal(DocumentCategory.Document, reanalyzed.PredictedType);
        Assert.True(reanalyzed.IsConfirmed);
        Assert.Equal(DocumentCategory.Form, reanalyzed.ConfirmedType);
        Assert.Equal(DocumentCategory.Form, harness.FakeAi.LastAnalyzeType);
        Assert.Equal("srp", reanalyzed.LanguageHint);
    }

    [Fact]
    public async Task DeleteDocument_CommitsDatabaseBeforeDeletingPhysicalFiles()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"glyphledger-deldoc-{Guid.NewGuid():N}.db");
        var tracker = new OrderCheckingStorageWrapper();

        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Database:Provider"] = "Sqlite",
                        ["Database:ConnectionString"] = $"Data Source={dbPath}",
                        ["Database:AutoCreate"] = "true",
                        ["Jwt:SigningKey"] = "GlyphLedger-Super-Secret-Test-Signing-Key-2026-AtLeast32Chars!",
                        ["Processing:RetryDelaySeconds"] = "0",
                        ["DemoSeed:Enabled"] = "false"
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IFileStorageService>();
                    services.AddSingleton<IFileStorageService>(tracker);
                });
            });

            tracker.SetServices(factory.Services);

            using var client = factory.CreateClient();
            var regResp = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(
                "deldoc_user", "deldoc@glyphledger.local", "Del", "Doc", "Password123!"));
            var auth = await regResp.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.AccessToken);

            var folderResp = await client.PostAsJsonAsync("/api/folders", new CreateFolderRequest("DelDoc"));
            var folder = await folderResp.Content.ReadFromJsonAsync<FolderDto>(JsonOptions);

            var docId = Guid.NewGuid();
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
                db.Documents.Add(new Document
                {
                    Id = docId,
                    FolderId = folder!.Id,
                    OriginalFileName = "sample.png",
                    StoredFilePath = $"{docId}/original.png",
                    MimeType = "image/png",
                    FileSizeBytes = 100,
                    PageCount = 1,
                    UploadedByUserId = auth.User.Id,
                    Pages =
                    [
                        new DocumentPage
                        {
                            Id = Guid.NewGuid(),
                            DocumentId = docId,
                            PageNumber = 1,
                            ImageStoredPath = $"{docId}/original.png",
                            Width = 100,
                            Height = 100
                        }
                    ]
                });
                await db.SaveChangesAsync();
            }

            var delResp = await client.DeleteAsync($"/api/documents/{docId}");
            Assert.Equal(HttpStatusCode.NoContent, delResp.StatusCode);
            Assert.True(tracker.DeleteCalled);
            Assert.True(tracker.DocumentDeletedFromDbBeforeCleanup);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath))
            {
                try { File.Delete(dbPath); } catch { }
            }
        }
    }

    [Fact]
    public async Task MlEndpoints_RequireAuth_AndProxyMetricsAndRetrain()
    {
        await using var harness = await TestHarness.CreateAsync();

        var unauthMetrics = await harness.Client.GetAsync("/api/ml/metrics");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthMetrics.StatusCode);

        await harness.RegisterAndAuthenticateAsync("ml_user", "ml@glyphledger.local");

        var metricsResp = await harness.Client.GetAsync("/api/ml/metrics");
        Assert.Equal(HttpStatusCode.OK, metricsResp.StatusCode);
        var metrics = await metricsResp.Content.ReadFromJsonAsync<ModelMetricsDto>(JsonOptions);
        Assert.NotNull(metrics);
        Assert.Equal("v1", metrics!.ModelVersion);

        var retrainResp = await harness.Client.PostAsync("/api/ml/retrain", null);
        Assert.Equal(HttpStatusCode.OK, retrainResp.StatusCode);
        var retrained = await retrainResp.Content.ReadFromJsonAsync<ModelMetricsDto>(JsonOptions);
        Assert.NotNull(retrained);
        Assert.Equal("v2", retrained!.ModelVersion);
    }

    [Fact]
    public async Task DemoDataSeeder_SeedsWhenEnabled_AndHandlesAiFailureGracefully()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"glyphledger-seed-{Guid.NewGuid():N}.db");
        var storageRoot = Path.Combine(Path.GetTempPath(), $"glyphledger-seed-store-{Guid.NewGuid():N}");
        var sampleDir = Path.Combine(Path.GetTempPath(), $"glyphledger-samples-{Guid.NewGuid():N}");
        Directory.CreateDirectory(sampleDir);

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(sampleDir, "id-driver-license.png"), ValidPngHeader);
            var fakeAi = new FakeAiEngineClient { ThrowOnAnalyze = true };

            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Database:Provider"] = "Sqlite",
                        ["Database:ConnectionString"] = $"Data Source={dbPath}",
                        ["Database:AutoCreate"] = "true",
                        ["Jwt:SigningKey"] = "GlyphLedger-Super-Secret-Test-Signing-Key-2026-AtLeast32Chars!",
                        ["Storage:RootPath"] = storageRoot,
                        ["DemoSeed:Enabled"] = "true",
                        ["DemoSeed:SampleDocumentsPath"] = sampleDir
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IAiEngineClient>();
                    services.AddSingleton<IAiEngineClient>(fakeAi);
                });
            });

            using var client = factory.CreateClient();
            var healthResp = await client.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);

            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
            var demoUser = await db.Users.SingleOrDefaultAsync(u => u.Username == "demo");
            Assert.NotNull(demoUser);
            var sampleFolder = await db.Folders.SingleOrDefaultAsync(f => f.Name == "Sample Documents");
            Assert.NotNull(sampleFolder);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDeleteFile(dbPath);
            TryDeleteDir(storageRoot);
            TryDeleteDir(sampleDir);
        }
    }

    [Fact]
    public async Task DemoDataSeeder_SeedsSampleDocumentsWhenAiSucceeds()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"glyphledger-seedok-{Guid.NewGuid():N}.db");
        var storageRoot = Path.Combine(Path.GetTempPath(), $"glyphledger-seedok-store-{Guid.NewGuid():N}");
        var sampleDir = Path.Combine(Path.GetTempPath(), $"glyphledger-samplesok-{Guid.NewGuid():N}");
        Directory.CreateDirectory(sampleDir);

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(sampleDir, "id-driver-license.png"), ValidPngHeader);
            await File.WriteAllBytesAsync(Path.Combine(sampleDir, "doc-serbian-enzynorm.png"), ValidPngHeader);
            var fakeAi = new FakeAiEngineClient();

            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Database:Provider"] = "Sqlite",
                        ["Database:ConnectionString"] = $"Data Source={dbPath}",
                        ["Database:AutoCreate"] = "true",
                        ["Jwt:SigningKey"] = "GlyphLedger-Super-Secret-Test-Signing-Key-2026-AtLeast32Chars!",
                        ["Storage:RootPath"] = storageRoot,
                        ["DemoSeed:Enabled"] = "true",
                        ["DemoSeed:SampleDocumentsPath"] = sampleDir
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IAiEngineClient>();
                    services.AddSingleton<IAiEngineClient>(fakeAi);
                });
            });

            using var client = factory.CreateClient();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);

            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
            var docs = await db.Documents.OrderBy(d => d.OriginalFileName).ToListAsync();
            Assert.Equal(2, docs.Count);
            Assert.Contains(docs, d => d.OriginalFileName == "id-driver-license.png" && d.LanguageHint == "auto");
            Assert.Contains(docs, d => d.OriginalFileName == "doc-serbian-enzynorm.png" && d.LanguageHint == "srp");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDeleteFile(dbPath);
            TryDeleteDir(storageRoot);
            TryDeleteDir(sampleDir);
        }
    }

    [Fact]
    public void FileSignatureValidator_ValidatesAllSupportedFormatsAndRejectsSpoofs()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0];
        byte[] webp = [0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50];
        byte[] tiffLe = [0x49, 0x49, 0x2A, 0x00, 0x08, 0x00];
        byte[] tiffBe = [0x4D, 0x4D, 0x00, 0x2A, 0x00, 0x08];

        Assert.Equal((true, null, "image/jpeg"), FileSignatureValidator.Validate("photo.jpg", jpeg.Length, new MemoryStream(jpeg)));
        Assert.Equal((true, null, "image/jpeg"), FileSignatureValidator.Validate("photo.jpeg", jpeg.Length, new MemoryStream(jpeg)));
        Assert.Equal((true, null, "image/webp"), FileSignatureValidator.Validate("pic.webp", webp.Length, new MemoryStream(webp)));
        Assert.Equal((true, null, "image/tiff"), FileSignatureValidator.Validate("scan.tif", tiffLe.Length, new MemoryStream(tiffLe)));
        Assert.Equal((true, null, "image/tiff"), FileSignatureValidator.Validate("scan.tiff", tiffBe.Length, new MemoryStream(tiffBe)));
        Assert.Equal((true, null, "application/pdf"), FileSignatureValidator.Validate("doc.pdf", ValidPdfHeader.Length, new MemoryStream(ValidPdfHeader)));

        // Extension / magic mismatch -> invalid
        var mismatch = FileSignatureValidator.Validate("fake.webp", jpeg.Length, new MemoryStream(jpeg));
        Assert.False(mismatch.IsValid);
    }

    [Fact]
    public void InMemoryDocumentLockTracker_ExpiresAfter15Minutes_AndPreservesMultiTabLock()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero));
        var tracker = new InMemoryDocumentLockTracker(clock);
        var docId = Guid.NewGuid();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();

        tracker.JoinDocument(docId, "conn-a1", userA, "alice");
        tracker.JoinDocument(docId, "conn-a2", userA, "alice");
        var (acquired, _) = tracker.TryAcquireLock(docId, userA, "alice", "conn-a1");
        Assert.True(acquired);
        Assert.False(tracker.CanUserEdit(docId, userB));

        // Disconnecting conn-a1 preserves lock because alice still has conn-a2
        var disconnect1 = tracker.Disconnect("conn-a1");
        var update1 = Assert.Single(disconnect1);
        Assert.False(update1.LockReleased);
        Assert.False(tracker.CanUserEdit(docId, userB));

        // Re-acquire on conn-a2 then advance 15 minutes -> lock expires
        clock.Advance(TimeSpan.FromMinutes(15));
        Assert.True(tracker.CanUserEdit(docId, userB));
        Assert.False(tracker.GetLockState(docId).IsLocked);
    }

    [Fact]
    public void InMemoryDocumentLockTracker_RestLockRefreshPreservesSignalRBinding_AndDisconnectReleasesLock()
    {
        var tracker = new InMemoryDocumentLockTracker();
        var docId = Guid.NewGuid();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();

        // Sequence 1: SignalR join -> SignalR lock -> REST lock refresh -> SignalR disconnect releases lock
        tracker.JoinDocument(docId, "conn-1", userA, "alice");
        var (signalrAcquired, _) = tracker.TryAcquireLock(docId, userA, "alice", "conn-1");
        Assert.True(signalrAcquired);

        var (restRefreshed, _) = tracker.TryAcquireLock(docId, userA, "alice", $"rest:{userA}");
        Assert.True(restRefreshed);
        Assert.False(tracker.CanUserEdit(docId, userB));

        var disconnect1 = tracker.Disconnect("conn-1");
        var update1 = Assert.Single(disconnect1);
        Assert.True(update1.LockReleased);
        Assert.False(tracker.GetLockState(docId).IsLocked);
        Assert.True(tracker.CanUserEdit(docId, userB));

        // Sequence 2: SignalR join -> REST lock -> SignalR disconnect also releases lock
        tracker.JoinDocument(docId, "conn-2", userA, "alice");
        var (restAcquired, _) = tracker.TryAcquireLock(docId, userA, "alice", $"rest:{userA}");
        Assert.True(restAcquired);
        Assert.False(tracker.CanUserEdit(docId, userB));

        var disconnect2 = tracker.Disconnect("conn-2");
        var update2 = Assert.Single(disconnect2);
        Assert.True(update2.LockReleased);
        Assert.False(tracker.GetLockState(docId).IsLocked);
        Assert.True(tracker.CanUserEdit(docId, userB));
    }

    [Fact]
    public async Task Upload_ExactMax20MbPng_AndMultiFileBatch_SucceedWithFramingHeadroom()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("headroom_user", "headroom@glyphledger.local");
        var folder = await harness.CreateFolderAsync("LargeBatch");

        // Exact 20 MB file (20_971_520 bytes) + multipart framing overhead must succeed
        var exact20Mb = new byte[FileSignatureValidator.MaxFileSizeBytes];
        ValidPngHeader.CopyTo(exact20Mb, 0);
        var exactResp = await harness.UploadAsync(folder.Id, "exact-20mb.png", "image/png", exact20Mb);
        Assert.Equal(HttpStatusCode.Created, exactResp.StatusCode);

        // Multi-file batch of two 12 MB valid PNGs (> 24 MB total) must succeed
        var twelveMbA = new byte[12 * 1024 * 1024];
        var twelveMbB = new byte[12 * 1024 * 1024];
        ValidPngHeader.CopyTo(twelveMbA, 0);
        ValidPngHeader.CopyTo(twelveMbB, 0);

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(folder.Id.ToString()), "folderId");
        form.Add(new StringContent("auto"), "languageHint");
        var contentA = new ByteArrayContent(twelveMbA);
        contentA.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(contentA, "files", "batch-a.png");
        var contentB = new ByteArrayContent(twelveMbB);
        contentB.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(contentB, "files", "batch-b.png");

        var batchResp = await harness.Client.PostAsync("/api/documents", form);
        Assert.Equal(HttpStatusCode.Created, batchResp.StatusCode);
        var batchDocs = await batchResp.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions);
        Assert.NotNull(batchDocs);
        Assert.Equal(2, batchDocs!.Count);
    }

    [Fact]
    public async Task AiEngineHttpClient_UsesSnakeCaseWireContracts()
    {
        var requests = new List<(HttpMethod Method, string Path, string Body)>();
        var handler = new StubHttpMessageHandler(async req =>
        {
            var body = req.Content is null ? string.Empty : await req.Content.ReadAsStringAsync();
            requests.Add((req.Method, req.RequestUri!.AbsolutePath, body));

            return req.RequestUri.AbsolutePath switch
            {
                "/v1/analyze" => JsonResponse("""
                    {
                      "page_count": 1,
                      "pages": [{
                        "page_number": 1,
                        "width": 640,
                        "height": 480,
                        "rendered_png_base64": null,
                        "lines": [{ "line_index": 0, "text": "ID", "confidence": 0.99, "bbox": { "x1": 0.1, "y1": 0.2, "x2": 0.3, "y2": 0.4 } }],
                        "faces": [{ "x1": 0.5, "y1": 0.1, "x2": 0.8, "y2": 0.6 }]
                      }],
                      "full_text": "ID",
                      "has_face": true,
                      "face_count": 1,
                      "classification": {
                        "predicted_category": "IdCard",
                        "confidence": 0.95,
                        "probabilities": { "IdCard": 0.95, "Document": 0.03, "Form": 0.02 },
                        "model_version": "v1",
                        "explainability": { "top_tokens": ["id"], "signals": ["Face detected"] }
                      },
                      "extracted_fields": { "full_name": "JANE" },
                      "ocr_engine_used": "rapidocr"
                    }
                    """),
                "/v1/classify" => JsonResponse("""
                    {
                      "classification": {
                        "predicted_category": "Form",
                        "confidence": 0.89,
                        "probabilities": { "Form": 0.89, "Document": 0.07, "IdCard": 0.04 },
                        "model_version": "v1",
                        "explainability": { "top_tokens": ["form"], "signals": [] }
                      },
                      "extracted_fields": { "applicant": "JANE" }
                    }
                    """),
                "/v1/active-learning/samples" => JsonResponse("""
                    {
                      "accepted": true,
                      "deduplicated": false,
                      "content_hash": "hash123",
                      "total_active_samples": 2,
                      "retrained": true,
                      "model_version": "v2"
                    }
                    """),
                "/v1/metrics" or "/v1/train" => JsonResponse("""
                    {
                      "model_version": "v2",
                      "total_samples": 62,
                      "seed_samples": 60,
                      "active_learning_samples": 2,
                      "class_counts": { "IdCard": 20, "Document": 21, "Form": 21 },
                      "accuracy": 0.96,
                      "macro_f1": 0.95,
                      "labels": ["Document", "Form", "IdCard"],
                      "per_class": { "Document": { "precision": 0.95, "recall": 0.95, "f1": 0.95, "support": 21 } },
                      "confusion_matrix": [[20, 1, 0], [0, 20, 1], [0, 0, 20]],
                      "trained_at_utc": "2026-12-19T10:30:00Z",
                      "history": [{ "model_version": "v2", "total_samples": 62, "accuracy": 0.96, "macro_f1": 0.95, "trained_at_utc": "2026-12-19T10:30:00Z" }]
                    }
                    """),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://ai-engine.local/") };
        var client = new AiEngineHttpClient(http, NullLogger<AiEngineHttpClient>.Instance);

        using var ms = new MemoryStream(ValidPngHeader);
        var analyzed = await client.AnalyzeDocumentAsync(ms, "card.png", "srp", DocumentCategory.Invoice, CancellationToken.None);
        Assert.True(ms.CanRead); // stream left open
        Assert.True(analyzed.HasFace);
        Assert.Equal(DocumentCategory.IdCard, analyzed.Classification.PredictedCategory);
        Assert.Equal("JANE", analyzed.ExtractedFields.GetProperty("full_name").GetString());
        Assert.Contains("language_hint", requests[0].Body);
        Assert.Contains("Invoice", requests[0].Body);

        var classified = await client.ClassifyTextAsync(new AiClassifyRequest(
            [new DocumentPageDto(1, 1, 1, "", [], [new OcrLineItemDto(Guid.Empty, 1, 0, "form text", "form text", false, 1, 0.1, 0.2, 0.3, 0.4)], [])],
            [],
            false,
            DocumentCategory.Form), CancellationToken.None);
        Assert.Equal(DocumentCategory.Form, classified.Classification.PredictedCategory);
        Assert.Contains("\"has_face\":false", requests[1].Body);
        Assert.Contains("\"text\":\"form text\",\"lines\":[\"form text\"]", requests[1].Body);
        Assert.Contains("\"y2\":0.4", requests[1].Body);
        Assert.Contains("\"category\":\"Form\"", requests[1].Body);

        var al = await client.AddActiveLearningSampleAsync("form text", DocumentCategory.Form, true, true, "user-1", CancellationToken.None);
        Assert.True(al.Retrained);
        Assert.Equal("v2", al.ModelVersion);
        Assert.Contains("\"auto_retrain\":true", requests[2].Body);
        Assert.Contains("\"source\":\"user-1\"", requests[2].Body);

        var metrics = await client.GetMetricsAsync(CancellationToken.None);
        Assert.Equal(0.95, metrics.MacroF1);
        Assert.Equal(2, metrics.ActiveLearningSamples);

        var trained = await client.TriggerRetrainAsync(CancellationToken.None);
        Assert.Equal("v2", trained.ModelVersion);
    }

    [Fact]
    public async Task AiEngineHttpClient_SurfacesTimeoutAndMalformedPayloadAsHttpRequestException()
    {
        using var slowHttp = new HttpClient(new HangingHttpMessageHandler())
        {
            BaseAddress = new Uri("http://ai-engine.local/"),
            Timeout = TimeSpan.FromMilliseconds(50)
        };
        var slowClient = new AiEngineHttpClient(slowHttp, NullLogger<AiEngineHttpClient>.Instance);
        await Assert.ThrowsAsync<HttpRequestException>(() => slowClient.GetMetricsAsync(CancellationToken.None));

        using var brokenHttp = new HttpClient(new StubHttpMessageHandler(_ => Task.FromResult(JsonResponse("{not json"))))
        {
            BaseAddress = new Uri("http://ai-engine.local/")
        };
        var brokenClient = new AiEngineHttpClient(brokenHttp, NullLogger<AiEngineHttpClient>.Instance);
        await Assert.ThrowsAsync<HttpRequestException>(() => brokenClient.GetMetricsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Upload_UnreadableFileFails_WithoutAffectingTheRestOfTheBatch()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("batch_user", "batch@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Batch");
        harness.FakeAi.AnalyzeFailure = name => name == "locked.pdf"
            ? new HttpRequestException("PDF is encrypted", null, HttpStatusCode.BadRequest)
            : null;

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(folder.Id.ToString()), "folderId");
        form.Add(new ByteArrayContent(ValidPngHeader), "files", "good.png");
        form.Add(new ByteArrayContent(ValidPdfHeader), "files", "locked.pdf");
        var resp = await harness.Client.PostAsync("/api/documents", form);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);

        var docs = await resp.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions);
        var good = await harness.WaitUntilReadAsync(docs!.Single(d => d.OriginalFileName == "good.png").Id);
        var locked = await harness.WaitUntilReadAsync(docs!.Single(d => d.OriginalFileName == "locked.pdf").Id);
        Assert.Equal(DocumentStatus.Ready, good.Status);
        Assert.Equal(DocumentStatus.Failed, locked.Status);
        Assert.Contains("password-protected", locked.ErrorMessage);
    }

    [Fact]
    public async Task Upload_AiEngineOffline_FailsAfterRetries_ThenReadingAgainRecovers()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("offline_user", "offline@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Offline");

        var hintResp = await harness.UploadAsync(folder.Id, "a.png", "image/png", ValidPngHeader, new string('x', 33));
        Assert.Equal(HttpStatusCode.BadRequest, hintResp.StatusCode);

        var attempts = 0;
        harness.FakeAi.AnalyzeFailure = _ =>
        {
            attempts++;
            return new HttpRequestException("offline");
        };
        var upload = await harness.UploadAsync(folder.Id, "a.png", "image/png", ValidPngHeader);
        var failed = Assert.Single((await upload.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions))!);
        Assert.Equal(DocumentStatus.Failed, failed.Status);
        Assert.Equal(3, attempts);

        harness.FakeAi.AnalyzeFailure = null;
        await harness.Client.PostAsync($"/api/documents/{failed.Id}/reanalyze", null);
        var recovered = await harness.WaitUntilReadAsync(failed.Id);
        Assert.Equal(DocumentStatus.Ready, recovered.Status);
        Assert.Null(recovered.ErrorMessage);

        // A later failure must not take away text that was already read.
        harness.FakeAi.AnalyzeFailure = _ => new HttpRequestException("offline");
        await harness.Client.PostAsync($"/api/documents/{failed.Id}/reanalyze", null);
        var kept = await harness.WaitUntilReadAsync(failed.Id);
        Assert.Equal(DocumentStatus.Ready, kept.Status);
        Assert.NotNull(kept.ErrorMessage);
        Assert.Single(kept.Pages[0].Lines);
    }

    [Fact]
    public async Task Delete_DocumentOrFolderLockedByAnotherUser_Returns409_UntilUnlocked()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("owner_a", "owner_a@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Locked");
        var uploadResp = await harness.UploadAsync(folder.Id, "doc.png", "image/png", ValidPngHeader);
        var doc = Assert.Single((await uploadResp.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions))!);
        await harness.Client.PostAsync($"/api/documents/{doc.Id}/lock", null);

        using var clientB = harness.CreateClient();
        await harness.RegisterOnClientAsync(clientB, "other_b", "other_b@glyphledger.local");
        await harness.ShareAsync(folder.Id, "other_b");
        Assert.Equal(HttpStatusCode.Conflict, (await clientB.DeleteAsync($"/api/documents/{doc.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.DeleteAsync($"/api/folders/{folder.Id}")).StatusCode);

        // The owner cannot delete the folder from under someone who is editing in it.
        await harness.Client.PostAsync($"/api/documents/{doc.Id}/unlock", null);
        await clientB.PostAsync($"/api/documents/{doc.Id}/lock", null);
        Assert.Equal(HttpStatusCode.Conflict, (await harness.Client.DeleteAsync($"/api/folders/{folder.Id}")).StatusCode);
        await clientB.PostAsync($"/api/documents/{doc.Id}/unlock", null);
        await harness.Client.PostAsync($"/api/documents/{doc.Id}/lock", null);

        // The lock holder may delete, which also drops the lock.
        Assert.Equal(HttpStatusCode.NoContent, (await harness.Client.DeleteAsync($"/api/documents/{doc.Id}")).StatusCode);
        Assert.False(harness.Services.GetRequiredService<IDocumentLockTracker>().GetLockState(doc.Id).IsLocked);
        Assert.Equal(HttpStatusCode.NoContent, (await harness.Client.DeleteAsync($"/api/folders/{folder.Id}")).StatusCode);
    }

    [Fact]
    public async Task Register_UsernameShapedLikeAnotherUsersEmail_IsRejected_AndVictimCanStillLogIn()
    {
        await using var harness = await TestHarness.CreateAsync();
        using var attacker = harness.CreateClient();
        var resp = await attacker.PostAsJsonAsync("/api/auth/register", new RegisterRequest(
            "victim@glyphledger.local", "attacker@glyphledger.local", "A", "B", "Password123!"));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);

        await harness.RegisterAndAuthenticateAsync("victim", "victim@glyphledger.local");
        var login = await harness.Client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("Victim@glyphledger.local", "Password123!"));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task SignalR_JsonProtocol_UsesCamelCaseAndStringEnums()
    {
        await using var harness = await TestHarness.CreateAsync();
        var options = harness.Services.GetRequiredService<IOptions<JsonHubProtocolOptions>>().Value;
        Assert.Equal(JsonNamingPolicy.CamelCase, options.PayloadSerializerOptions.PropertyNamingPolicy);
        Assert.Contains(options.PayloadSerializerOptions.Converters, c => c is JsonStringEnumConverter);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request);
    }

    private sealed class HangingHttpMessageHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable");
        }
    }

    private static void TryDeleteFile(string path)
    {
        if (File.Exists(path))
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static void TryDeleteDir(string path)
    {
        if (Directory.Exists(path))
        {
            try { Directory.Delete(path, recursive: true); } catch { }
        }
    }

    internal sealed class TestHarness : IAsyncDisposable
    {
        private readonly WebApplicationFactory<Program> _factory;
        private readonly string _dbPath;
        public string StorageRoot { get; }
        public HttpClient Client { get; }
        public FakeAiEngineClient FakeAi { get; }
        public IServiceProvider Services => _factory.Services;

        private TestHarness(
            WebApplicationFactory<Program> factory,
            string dbPath,
            string storageRoot,
            FakeAiEngineClient fakeAi)
        {
            _factory = factory;
            _dbPath = dbPath;
            StorageRoot = storageRoot;
            FakeAi = fakeAi;
            Client = factory.CreateClient();
        }

        public static Task<TestHarness> CreateAsync(HttpMessageHandler? webhookReceiver = null)
        {
            var dbPath = Path.Combine(Path.GetTempPath(), $"glyphledger-doc-test-{Guid.NewGuid():N}.db");
            var storageRoot = Path.Combine(Path.GetTempPath(), $"glyphledger-store-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(storageRoot);
            var fakeAi = new FakeAiEngineClient();

            var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Database:Provider"] = "Sqlite",
                        ["Database:ConnectionString"] = $"Data Source={dbPath}",
                        ["Database:AutoCreate"] = "true",
                        ["Jwt:Issuer"] = "GlyphLedger.Test",
                        ["Jwt:Audience"] = "GlyphLedger.Test.Client",
                        ["Jwt:SigningKey"] = "GlyphLedger-Super-Secret-Test-Signing-Key-2026-AtLeast32Chars!",
                        ["Jwt:AccessTokenMinutes"] = "15",
                        ["Jwt:RefreshTokenDays"] = "7",
                        ["Storage:RootPath"] = storageRoot,
                        ["Processing:RetryDelaySeconds"] = "0",
                        ["DemoSeed:Enabled"] = "false"
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IAiEngineClient>();
                    services.AddSingleton<IAiEngineClient>(fakeAi);
                    // No test may send anything to the real internet.
                    services.AddHttpClient<GlyphLedger.Infrastructure.Webhooks.WebhookSender>()
                        .ConfigurePrimaryHttpMessageHandler(() => webhookReceiver ?? new HangingHttpMessageHandler());
                });
            });

            return Task.FromResult(new TestHarness(factory, dbPath, storageRoot, fakeAi));
        }

        public HttpClient CreateClient() => _factory.CreateClient();

        public async Task<AuthResponse> RegisterAndAuthenticateAsync(string username, string email)
        {
            var auth = await RegisterOnClientAsync(Client, username, email);
            return auth;
        }

        public async Task<AuthResponse> RegisterOnClientAsync(HttpClient client, string username, string email)
        {
            var resp = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(
                username, email, "Test", "User", "Password123!"));
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var auth = await resp.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
            Assert.NotNull(auth);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.AccessToken);
            return auth;
        }

        public async Task<FolderDto> CreateFolderAsync(string name)
        {
            var resp = await Client.PostAsJsonAsync("/api/folders", new CreateFolderRequest(name));
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            var folder = await resp.Content.ReadFromJsonAsync<FolderDto>(JsonOptions);
            Assert.NotNull(folder);
            return folder!;
        }

        public async Task<HttpResponseMessage> UploadAsync(
            Guid folderId,
            string fileName,
            string contentType,
            byte[] bytes,
            string languageHint = "auto",
            bool allowDuplicate = true)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(folderId.ToString()), "folderId");
            form.Add(new StringContent(languageHint), "languageHint");
            form.Add(new StringContent(allowDuplicate.ToString()), "allowDuplicate");
            var fileContent = new ByteArrayContent(bytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            form.Add(fileContent, "files", fileName);
            var response = await Client.PostAsync("/api/documents", form);
            if (response.StatusCode != HttpStatusCode.Created)
            {
                return response;
            }

            // Reading happens in the background; hand tests the documents as they look once it is done.
            var created = await response.Content.ReadFromJsonAsync<List<DocumentDetailDto>>(JsonOptions);
            var ready = new List<DocumentDetailDto>();
            foreach (var doc in created!)
            {
                Assert.Equal(DocumentStatus.Pending, doc.Status);
                ready.Add(await WaitUntilReadAsync(doc.Id));
            }

            response.Content = JsonContent.Create(ready, options: JsonOptions);
            return response;
        }

        public async Task<DocumentDetailDto> WaitUntilReadAsync(Guid documentId)
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                var doc = await Client.GetFromJsonAsync<DocumentDetailDto>($"/api/documents/{documentId}", JsonOptions);
                if (doc!.Status is DocumentStatus.Ready or DocumentStatus.Failed)
                {
                    return doc;
                }

                await Task.Delay(50);
            }

            throw new TimeoutException($"Document {documentId} was not read in time.");
        }

        public async Task ShareAsync(Guid folderId, string username)
        {
            var response = await Client.PostAsJsonAsync($"/api/folders/{folderId}/members", new AddFolderMemberRequest(username));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _factory.DisposeAsync();
            SqliteConnection.ClearAllPools();
            TryDeleteFile(_dbPath);
            TryDeleteDir(StorageRoot);
        }
    }

    internal sealed class FakeAiEngineClient : IAiEngineClient
    {
        public bool ThrowOnAnalyze { get; set; }
        public Func<string, Exception?>? AnalyzeFailure { get; set; }
        public bool LastClassifyHasFace { get; private set; }
        public string? LastClassifyText { get; private set; }
        public DocumentCategory LastActiveLearningCategory { get; private set; }
        public bool LastActiveLearningHasFace { get; private set; }

        public AiAnalyzeResult NextAnalyzeResult { get; set; } = new(
            PageCount: 1,
            Pages:
            [
                new AiPageResult(
                    1, 800, 500, null,
                    [new AiOcrLineResult(0, "DRIVER LICENSE", 0.98, new BoundingBoxDto(0.1, 0.1, 0.5, 0.18))],
                    [])
            ],
            FullText: "DRIVER LICENSE",
            HasFace: false,
            FaceCount: 0,
            Classification: new AiClassificationResult(
                DocumentCategory.IdCard,
                0.90,
                new Dictionary<string, double> { ["IdCard"] = 0.90, ["Document"] = 0.05, ["Form"] = 0.05 },
                "v1",
                new ExplainabilityDto(["driver", "license"], [])),
            ExtractedFields: JsonSerializer.SerializeToElement(new { full_name = "JOHN DOE" }),
            OcrEngineUsed: "rapidocr");

        public Task<AiAnalyzeResult> AnalyzeDocumentAsync(
            Stream fileStream, string fileName, string languageHint, DocumentCategory? confirmedType, CancellationToken ct)
        {
            LastAnalyzeType = confirmedType;
            if (ThrowOnAnalyze)
            {
                throw new HttpRequestException("Simulated AI engine offline");
            }

            if (AnalyzeFailure?.Invoke(fileName) is { } failure)
            {
                throw failure;
            }

            return Task.FromResult(NextAnalyzeResult);
        }

        public DocumentCategory? LastAnalyzeType { get; private set; }
        public AiClassifyRequest? LastClassifyRequest { get; private set; }
        public object? NextClassifyFields { get; set; }

        public Task<AiClassifyResult> ClassifyTextAsync(AiClassifyRequest request, CancellationToken ct)
        {
            LastClassifyRequest = request;
            var hasFace = request.HasFace;
            var fullText = string.Join("\n", request.Pages.SelectMany(p => p.Lines.Select(l => l.Text)));
            LastClassifyHasFace = hasFace;
            LastClassifyText = fullText;
            var category = hasFace ? DocumentCategory.IdCard : DocumentCategory.Document;
            return Task.FromResult(new AiClassifyResult(
                new AiClassificationResult(
                    category,
                    0.95,
                    new Dictionary<string, double> { ["IdCard"] = hasFace ? 0.95 : 0.05, ["Document"] = hasFace ? 0.03 : 0.90, ["Form"] = 0.02 },
                    "v1",
                    new ExplainabilityDto(["edited"], hasFace ? ["Face detected"] : [])),
                JsonSerializer.SerializeToElement(NextClassifyFields ?? new { full_text_length = fullText.Length })));
        }

        public Task<ActiveLearningResultDto> AddActiveLearningSampleAsync(
            string fullText, DocumentCategory category, bool hasFace, bool autoRetrain, string source, CancellationToken ct)
        {
            LastActiveLearningCategory = category;
            LastActiveLearningHasFace = hasFace;
            return Task.FromResult(new ActiveLearningResultDto(
                Accepted: true,
                Deduplicated: false,
                ContentHash: "abc123",
                TotalActiveSamples: 1,
                Retrained: false,
                ModelVersion: "v1"));
        }

        public IReadOnlyList<DocumentPageDto>? LastPdfPages { get; private set; }

        public Task<double[][]?> FindPageCornersAsync(Stream photo, CancellationToken ct) => ThrowOnAnalyze
            ? throw new HttpRequestException("Simulated AI engine offline")
            : Task.FromResult<double[][]?>([[0.1, 0.1], [0.9, 0.1], [0.9, 0.9], [0.1, 0.9]]);

        public Task<byte[]> BuildSearchablePdfAsync(
            Stream fileStream, string fileName, IReadOnlyList<DocumentPageDto> pages, CancellationToken ct)
        {
            LastPdfPages = pages;
            return ThrowOnAnalyze
                ? throw new HttpRequestException("Simulated AI engine offline")
                : Task.FromResult("%PDF-fake"u8.ToArray());
        }

        public List<string> RemovedSampleSources { get; } = [];

        public Task RemoveActiveLearningSamplesAsync(string source, CancellationToken ct)
        {
            if (ThrowOnAnalyze)
            {
                throw new HttpRequestException("Simulated AI engine offline");
            }

            RemovedSampleSources.Add(source);
            return Task.CompletedTask;
        }

        public Task<ModelMetricsDto> GetMetricsAsync(CancellationToken ct) =>
            Task.FromResult(BuildMetrics("v1"));

        public Task<ModelMetricsDto> TriggerRetrainAsync(CancellationToken ct) =>
            Task.FromResult(BuildMetrics("v2"));

        private static ModelMetricsDto BuildMetrics(string version) => new(
            ModelVersion: version,
            TotalSamples: 60,
            SeedSamples: 60,
            ActiveLearningSamples: 0,
            ClassCounts: new Dictionary<string, int> { ["IdCard"] = 20, ["Document"] = 20, ["Form"] = 20 },
            Accuracy: 0.95,
            MacroF1: 0.95,
            Labels: ["Document", "Form", "IdCard"],
            PerClass: new Dictionary<string, ClassMetricDto>
            {
                ["Document"] = new(0.95, 0.95, 0.95, 20),
                ["Form"] = new(0.95, 0.95, 0.95, 20),
                ["IdCard"] = new(0.95, 0.95, 0.95, 20)
            },
            ConfusionMatrix: [[19, 1, 0], [0, 19, 1], [0, 1, 19]],
            TrainedAtUtc: "2026-12-19T10:00:00Z",
            History: [new ModelVersionSummaryDto(version, 60, 0.95, 0.95, "2026-12-19T10:00:00Z")]);
    }

    private sealed class OrderCheckingStorageWrapper : IFileStorageService
    {
        private IServiceProvider? _services;
        public bool DeleteCalled { get; private set; }
        public bool DocumentDeletedFromDbBeforeCleanup { get; private set; }

        public void SetServices(IServiceProvider services) => _services = services;

        public (bool IsValid, ApiError? Error, string DetectedMimeType) ValidateUpload(
            string fileName, string? contentType, long length, Stream headerStream) =>
            (true, null, "image/png");

        public Task<string> SaveOriginalAsync(Guid documentId, string extension, Stream content, CancellationToken ct) =>
            Task.FromResult($"{documentId}/original{extension}");

        public Task<string> SaveRenderedPagePngAsync(Guid documentId, int pageNumber, byte[] pngBytes, CancellationToken ct) =>
            Task.FromResult($"{documentId}/page_{pageNumber}.png");

        public Task<Stream?> OpenReadAsync(string storedRelativePath, CancellationToken ct) =>
            Task.FromResult<Stream?>(null);

        public async Task DeleteDocumentFilesAsync(Guid documentId, IEnumerable<string> storedPaths, CancellationToken ct)
        {
            DeleteCalled = true;
            using var scope = _services!.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
            DocumentDeletedFromDbBeforeCleanup = !await db.Documents.AnyAsync(d => d.Id == documentId, ct);
            throw new IOException("Simulated transient storage error");
        }
    }

    private sealed class TestHubProxy
    {
        public List<(string Group, string Method, object?[] Args)> GroupMessages { get; } = [];
        public IHubCallerClients Clients { get; }
        public IGroupManager Groups { get; }

        public TestHubProxy()
        {
            Clients = new FakeHubCallerClients(GroupMessages);
            Groups = new FakeGroupManager();
        }

        private sealed class FakeHubCallerClients(List<(string Group, string Method, object?[] Args)> messages) : IHubCallerClients
        {
            private readonly IClientProxy _noop = new NoopClientProxy();

            public IClientProxy All => _noop;
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => _noop;
            public IClientProxy Caller => _noop;
            public IClientProxy Client(string connectionId) => _noop;
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => _noop;
            public IClientProxy Group(string groupName) => new RecordingClientProxy(groupName, messages);
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => _noop;
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => _noop;
            public IClientProxy Others => _noop;
            public IClientProxy OthersInGroup(string groupName) => _noop;
            public IClientProxy User(string userId) => _noop;
            public IClientProxy Users(IReadOnlyList<string> userIds) => _noop;
        }

        private sealed class RecordingClientProxy(string group, List<(string Group, string Method, object?[] Args)> messages) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                messages.Add((group, method, args));
                return Task.CompletedTask;
            }
        }

        private sealed class NoopClientProxy : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }

        private sealed class FakeGroupManager : IGroupManager
        {
            public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }
    }

    private sealed class FakeHubCallerContext(string connectionId, Guid userId, string username) : HubCallerContext
    {
        public override string ConnectionId { get; } = connectionId;
        public override string? UserIdentifier { get; } = userId.ToString();
        public override ClaimsPrincipal? User { get; } = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Name, username)
        ], "Test"));
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features { get; } = new Microsoft.AspNetCore.Http.Features.FeatureCollection();
        public override CancellationToken ConnectionAborted { get; } = CancellationToken.None;
        public override void Abort() { }
    }
}
