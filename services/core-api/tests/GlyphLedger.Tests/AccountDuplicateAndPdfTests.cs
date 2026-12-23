using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Ai;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace GlyphLedger.Tests;

public partial class DocumentsAndLockingTests
{
    private const string Password = "Password123!";

    private static Task<HttpResponseMessage> DeleteAccountAsync(HttpClient client, string password) =>
        client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/account")
        {
            Content = JsonContent.Create(new DeleteAccountRequest(password))
        });

    private static async Task<string?> MessageAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("message").GetString();

    [Fact]
    public async Task ChangePassword_NeedsTheCurrentOne_AndSignsOutOtherDevices()
    {
        await using var harness = await TestHarness.CreateAsync();
        var first = await harness.RegisterAndAuthenticateAsync("changer", "changer@glyphledger.local");

        var wrong = await harness.Client.PostAsJsonAsync(
            "/api/account/password", new ChangePasswordRequest("not it", "NewPassword456!"));
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var weak = await harness.Client.PostAsJsonAsync(
            "/api/account/password", new ChangePasswordRequest(Password, "short"));
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        var changed = await harness.Client.PostAsJsonAsync(
            "/api/account/password", new ChangePasswordRequest(Password, "NewPassword456!"));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var session = await changed.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);

        using var anonymous = harness.CreateClient();
        async Task<HttpStatusCode> Post(string path, object body) =>
            (await anonymous.PostAsJsonAsync(path, body)).StatusCode;
        Assert.Equal(HttpStatusCode.Unauthorized, await Post("/api/auth/refresh", new RefreshRequest(first.RefreshToken)));
        Assert.Equal(HttpStatusCode.OK, await Post("/api/auth/refresh", new RefreshRequest(session!.RefreshToken)));
        Assert.Equal(HttpStatusCode.Unauthorized, await Post("/api/auth/login", new LoginRequest("changer", Password)));
        Assert.Equal(HttpStatusCode.OK, await Post("/api/auth/login", new LoginRequest("changer", "NewPassword456!")));
    }

    [Fact]
    public async Task DeleteAccount_RemovesOwnFoldersAndFiles_ButKeepsWhatWasAddedToOthers()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("keeper", "keeper@glyphledger.local");
        var keptFolder = await harness.CreateFolderAsync("Kept");

        using var keeper = harness.CreateClient();
        keeper.DefaultRequestHeaders.Authorization = harness.Client.DefaultRequestHeaders.Authorization;
        var leaver = await harness.RegisterAndAuthenticateAsync("leaver", "leaver@glyphledger.local");
        var shared = await keeper.PostAsJsonAsync($"/api/folders/{keptFolder.Id}/members", new AddFolderMemberRequest("leaver"));
        Assert.Equal(HttpStatusCode.OK, shared.StatusCode);

        var ownFolder = await harness.CreateFolderAsync("Own");
        var own = await UploadReadingAsync(harness, ownFolder.Id, ("mine", 0.99));
        var added = await UploadReadingAsync(harness, keptFolder.Id, ("theirs", 0.99));
        Assert.Equal(HttpStatusCode.OK, (await harness.Client.PostAsync($"/api/documents/{added.Id}/lock", null)).StatusCode);
        Assert.Contains(Directory.GetFiles(harness.StorageRoot, "*", SearchOption.AllDirectories), f => f.Contains(own.Id.ToString()));

        Assert.Equal(HttpStatusCode.BadRequest, (await DeleteAccountAsync(harness.Client, "not it")).StatusCode);

        harness.FakeAi.ThrowOnAnalyze = true;
        Assert.Equal(HttpStatusCode.BadGateway, (await DeleteAccountAsync(harness.Client, Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await harness.Client.GetAsync($"/api/documents/{own.Id}")).StatusCode);

        harness.FakeAi.ThrowOnAnalyze = false;
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAccountAsync(harness.Client, Password)).StatusCode);

        Assert.Contains(leaver.User.Id.ToString(), harness.FakeAi.RemovedSampleSources);
        Assert.Equal(HttpStatusCode.Unauthorized, (await harness.Client.GetAsync("/api/auth/me")).StatusCode);
        Assert.DoesNotContain(
            Directory.GetFiles(harness.StorageRoot, "*", SearchOption.AllDirectories), f => f.Contains(own.Id.ToString()));

        var remaining = await keeper.GetFromJsonAsync<DocumentDetailDto>($"/api/documents/{added.Id}", JsonOptions);
        Assert.Equal(string.Empty, remaining!.UploadedByUsername);
        Assert.Null(remaining.LockedByUserId);

        using var scope = harness.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
        Assert.False(await db.Users.AnyAsync(u => u.Username == "leaver"));
        Assert.False(await db.Folders.AnyAsync(f => f.Id == ownFolder.Id));
        Assert.False(await db.Documents.AnyAsync(d => d.Id == own.Id));
        Assert.False(await db.RefreshTokens.AnyAsync(t => t.UserId == leaver.User.Id));
    }

    [Fact]
    public async Task DeleteAccount_WaitsWhileSomeoneElseEditsInItsFolder()
    {
        await using var harness = await TestHarness.CreateAsync();
        using var editor = harness.CreateClient();
        await harness.RegisterOnClientAsync(editor, "editor", "editor@glyphledger.local");
        await harness.RegisterAndAuthenticateAsync("host", "host@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Shared");
        await harness.ShareAsync(folder.Id, "editor");
        var doc = await UploadReadingAsync(harness, folder.Id, ("text", 0.99));

        await editor.PostAsync($"/api/documents/{doc.Id}/lock", null);
        Assert.Equal(HttpStatusCode.Conflict, (await DeleteAccountAsync(harness.Client, Password)).StatusCode);
        await editor.PostAsync($"/api/documents/{doc.Id}/unlock", null);
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAccountAsync(harness.Client, Password)).StatusCode);
    }

    [Fact]
    public async Task DemoAccount_CannotBeChangedOrDeleted()
    {
        await using var harness = await TestHarness.CreateAsync();
        var demo = await harness.RegisterAndAuthenticateAsync("demo", "demo@glyphledger.local");
        Assert.True(demo.User.IsDemo);

        var change = await harness.Client.PostAsJsonAsync(
            "/api/account/password", new ChangePasswordRequest(Password, "NewPassword456!"));
        Assert.Equal(HttpStatusCode.Forbidden, change.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteAccountAsync(harness.Client, Password)).StatusCode);
    }

    [Fact]
    public async Task Upload_FileThatIsAlreadyThere_IsRefusedWithItsPlace_UnlessAllowed()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("doubler", "doubler@glyphledger.local");
        var first = await harness.CreateFolderAsync("First");
        var second = await harness.CreateFolderAsync("Second");
        var original = await UploadReadingAsync(harness, first.Id, ("text", 0.99));

        var refused = await harness.UploadAsync(second.Id, "copy.png", "image/png", ValidPngHeader, allowDuplicate: false);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var duplicate = (await refused.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("duplicate");
        Assert.Equal(original.Id, duplicate.GetProperty("documentId").GetGuid());
        Assert.Equal("First", duplicate.GetProperty("folderName").GetString());

        var allowed = await harness.UploadAsync(second.Id, "copy.png", "image/png", ValidPngHeader);
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);

        // Another account must not learn that someone else has this file.
        await harness.RegisterAndAuthenticateAsync("stranger", "stranger@glyphledger.local");
        var ownFolder = await harness.CreateFolderAsync("Own");
        var separate = await harness.UploadAsync(ownFolder.Id, "scan.png", "image/png", ValidPngHeader, allowDuplicate: false);
        Assert.Equal(HttpStatusCode.Created, separate.StatusCode);
    }

    [Fact]
    public async Task OlderDocuments_GetTheirContentHashAfterStartup()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("older", "older@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Older");
        var doc = await UploadReadingAsync(harness, folder.Id, ("text", 0.99));

        using var scope = harness.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
        var expected = await db.Documents.Where(d => d.Id == doc.Id).Select(d => d.ContentHash).SingleAsync();
        Assert.Equal(64, expected!.Length);
        await db.Documents.ExecuteUpdateAsync(set => set.SetProperty(d => d.ContentHash, (string?)null));

        var worker = ActivatorUtilities.CreateInstance<GlyphLedger.Api.Background.ContentHashBackfillWorker>(harness.Services);
        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!;

        Assert.Equal(expected, await db.Documents.Where(d => d.Id == doc.Id).Select(d => d.ContentHash).SingleAsync());
    }

    [Fact]
    public async Task ExportPdf_UsesCorrectedText_AndReportsFailures()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("printer", "printer@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Pdf");
        var doc = await UploadReadingAsync(harness, folder.Id, ("Cacak", 0.5));
        var line = doc.Pages[0].Lines[0];
        await harness.Client.PutAsJsonAsync(
            $"/api/documents/{doc.Id}/lines", new UpdateDocumentLinesRequest([new UpdateLineItemDto(line.Id, "Čačak")]));

        var response = await harness.Client.GetAsync($"/api/documents/{doc.Id}/export?format=pdf");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("scan.pdf", response.Content.Headers.ContentDisposition!.FileNameStar);
        Assert.Equal("Čačak", Assert.Single(harness.FakeAi.LastPdfPages!).Lines[0].Text);

        harness.FakeAi.ThrowOnAnalyze = true;
        var failed = await harness.Client.GetAsync($"/api/documents/{doc.Id}/export?format=pdf");
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        Assert.Contains("PDF", await MessageAsync(failed));
    }

    [Fact]
    public async Task AiEngineHttpClient_SendsPagesAsAFile_AndReturnsThePdf()
    {
        var body = string.Empty;
        var handler = new StubHttpMessageHandler(async request =>
        {
            body = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("%PDF-1.7"u8.ToArray()) };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://ai-engine.local/") };
        var client = new AiEngineHttpClient(http, NullLogger<AiEngineHttpClient>.Instance);
        var page = new DocumentPageDto(
            2, 100, 100, "", [], [new OcrLineItemDto(Guid.NewGuid(), 2, 0, "abc", "abc", false, 1, 0.1, 0.2, 0.3, 0.4)], []);

        using var original = new MemoryStream(ValidPngHeader);
        var pdf = await client.BuildSearchablePdfAsync(original, "scan.png", [page], CancellationToken.None);

        Assert.Equal("%PDF-1.7"u8.ToArray(), pdf);
        Assert.Contains("""[{"page_number":2,"lines":[{"text":"abc","bbox":{"x1":0.1,"y1":0.2,"x2":0.3,"y2":0.4}}]}]""", body);
        Assert.Contains("filename=pages.json", body);
    }
}
