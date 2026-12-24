using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace GlyphLedger.Tests;

public class GlyphLedgerTestFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(),
        $"glyphledger-auth-test-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Provider"] = "Sqlite",
                ["Database:ConnectionString"] = $"Data Source={_dbPath}",
                ["Database:AutoCreate"] = "true",
                ["Jwt:Issuer"] = "GlyphLedger.Test",
                ["Jwt:Audience"] = "GlyphLedger.Test.Client",
                ["Jwt:SigningKey"] = "GlyphLedger-Super-Secret-Test-Signing-Key-2026-AtLeast32Chars!",
                ["Jwt:AccessTokenMinutes"] = "15",
                ["Jwt:RefreshTokenDays"] = "7",
                ["DemoSeed:Enabled"] = "false"
            });
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath))
        {
            try
            {
                File.Delete(_dbPath);
            }
            catch
            {
                // Best-effort cleanup of temp SQLite file
            }
        }
    }
}

public class AuthAndFoldersTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Health_ReturnsOk()
    {
        await using var factory = new GlyphLedgerTestFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("ok", payload.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Folders_Unauthenticated_Returns401()
    {
        await using var factory = new GlyphLedgerTestFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/folders");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Auth_RegisterHashesPassword_LoginWorks_WrongPassword401_Duplicate409()
    {
        await using var factory = new GlyphLedgerTestFactory();
        using var client = factory.CreateClient();

        const string rawPassword = "StrongPassword123!";
        var registerReq = new RegisterRequest(
            "alice_dev",
            "alice@glyphledger.local",
            "Alice",
            "Reviewer",
            rawPassword);

        var regResponse = await client.PostAsJsonAsync("/api/auth/register", registerReq);
        Assert.Equal(HttpStatusCode.OK, regResponse.StatusCode);

        var regAuth = await regResponse.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        Assert.NotNull(regAuth);
        Assert.False(string.IsNullOrWhiteSpace(regAuth!.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(regAuth.RefreshToken));
        Assert.Equal("alice_dev", regAuth.User.Username);
        Assert.Equal("alice@glyphledger.local", regAuth.User.Email);

        // Verify password stored in DB is hashed and != rawPassword
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
            var user = await db.Users.SingleAsync(u => u.Username == "alice_dev");
            Assert.NotEqual(rawPassword, user.PasswordHash);
            Assert.False(string.IsNullOrWhiteSpace(user.PasswordHash));
        }

        // Duplicate username -> 409 Conflict
        var dupUserResponse = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(
            "ALICE_DEV",
            "other@glyphledger.local",
            "Alice",
            "Two",
            rawPassword));
        Assert.Equal(HttpStatusCode.Conflict, dupUserResponse.StatusCode);

        // Duplicate email -> 409 Conflict
        var dupEmailResponse = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(
            "bob_dev",
            "ALICE@glyphledger.local",
            "Bob",
            "Two",
            rawPassword));
        Assert.Equal(HttpStatusCode.Conflict, dupEmailResponse.StatusCode);

        // Login by username -> 200 OK
        var loginResp = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("alice_dev", rawPassword));
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);

        // Login by email (case-insensitive) -> 200 OK
        var loginEmailResp = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("ALICE@GLYPHLEDGER.LOCAL", rawPassword));
        Assert.Equal(HttpStatusCode.OK, loginEmailResp.StatusCode);

        // Wrong password -> 401 Unauthorized
        var badLoginResp = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("alice_dev", "WrongPassword!"));
        Assert.Equal(HttpStatusCode.Unauthorized, badLoginResp.StatusCode);

        // /api/auth/me with Bearer token -> 200 OK
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", regAuth.AccessToken);
        var meResp = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);
        var me = await meResp.Content.ReadFromJsonAsync<UserDto>(JsonOptions);
        Assert.NotNull(me);
        Assert.Equal(regAuth.User.Id, me!.Id);
    }

    [Fact]
    public async Task Auth_RefreshTokenRotation_ReusingOldTokenReturns401()
    {
        await using var factory = new GlyphLedgerTestFactory();
        using var client = factory.CreateClient();

        var regResponse = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(
            "rotator",
            "rotator@glyphledger.local",
            "Rot",
            "User",
            "Password123!"));
        Assert.Equal(HttpStatusCode.OK, regResponse.StatusCode);
        var initialAuth = await regResponse.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        Assert.NotNull(initialAuth);

        // First refresh -> 200 OK with rotated token
        var refreshResp = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(initialAuth!.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refreshResp.StatusCode);
        var rotatedAuth = await refreshResp.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        Assert.NotNull(rotatedAuth);
        Assert.NotEqual(initialAuth.RefreshToken, rotatedAuth!.RefreshToken);

        // Reusing old refresh token -> 401 Unauthorized
        var reuseResp = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(initialAuth.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, reuseResp.StatusCode);

        // Logout revokes current refresh token -> 204 No Content, subsequent refresh -> 401
        var logoutResp = await client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(rotatedAuth.RefreshToken));
        Assert.Equal(HttpStatusCode.NoContent, logoutResp.StatusCode);

        var afterLogoutRefresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(rotatedAuth.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogoutRefresh.StatusCode);
    }

    [Fact]
    public async Task JwtBearer_QueryStringAccessToken_AcceptedOnDocumentsAndHubsOnly()
    {
        await using var factory = new GlyphLedgerTestFactory();
        using var client = factory.CreateClient();

        var regResponse = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(
            "query_user",
            "query@glyphledger.local",
            "Query",
            "User",
            "Password123!"));
        Assert.Equal(HttpStatusCode.OK, regResponse.StatusCode);
        var auth = await regResponse.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        Assert.NotNull(auth);

        // Query token must NOT authenticate /api/folders
        var foldersWithQuery = await client.GetAsync($"/api/folders?access_token={Uri.EscapeDataString(auth!.AccessToken)}");
        Assert.Equal(HttpStatusCode.Unauthorized, foldersWithQuery.StatusCode);

        // Verify OnMessageReceived extracts access_token on /api/documents/* and /hubs/documents*
        using var scope = factory.Services.CreateScope();
        var authService = scope.ServiceProvider.GetRequiredService<IAuthenticationService>();

        var docContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        docContext.Request.Path = "/api/documents/11111111-1111-1111-1111-111111111111/pages/1/image";
        docContext.Request.QueryString = new QueryString($"?access_token={Uri.EscapeDataString(auth.AccessToken)}");
        var docAuthResult = await authService.AuthenticateAsync(docContext, JwtBearerDefaults.AuthenticationScheme);
        Assert.True(docAuthResult.Succeeded);
        Assert.Equal(auth.User.Id.ToString(), docAuthResult.Principal?.FindFirstValue(ClaimTypes.NameIdentifier));

        var hubContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        hubContext.Request.Path = "/hubs/documents";
        hubContext.Request.QueryString = new QueryString($"?access_token={Uri.EscapeDataString(auth.AccessToken)}");
        var hubAuthResult = await authService.AuthenticateAsync(hubContext, JwtBearerDefaults.AuthenticationScheme);
        Assert.True(hubAuthResult.Succeeded);
        Assert.Equal(auth.User.Id.ToString(), hubAuthResult.Principal?.FindFirstValue(ClaimTypes.NameIdentifier));
    }

    [Fact]
    public async Task Folders_CrudAndTraversalValidation()
    {
        await using var factory = new GlyphLedgerTestFactory();
        using var client = factory.CreateClient();

        var regResponse = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(
            "folder_owner",
            "owner@glyphledger.local",
            "Folder",
            "Owner",
            "Password123!"));
        Assert.Equal(HttpStatusCode.OK, regResponse.StatusCode);
        var auth = await regResponse.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.AccessToken);

        // Initial GET /api/folders -> 200 OK []
        var listEmpty = await client.GetAsync("/api/folders");
        Assert.Equal(HttpStatusCode.OK, listEmpty.StatusCode);
        var emptyFolders = await listEmpty.Content.ReadFromJsonAsync<List<FolderDto>>(JsonOptions);
        Assert.NotNull(emptyFolders);
        Assert.Empty(emptyFolders!);

        // Reject path traversal & slash characters -> 400 Bad Request
        foreach (var badName in new[] { "../traversal", "foo/bar", @"foo\bar", "   ", new string('a', 81) })
        {
            var badResp = await client.PostAsJsonAsync("/api/folders", new CreateFolderRequest(badName));
            Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);
        }

        // Create valid folder -> 201 Created
        var createResp = await client.PostAsJsonAsync("/api/folders", new CreateFolderRequest("Invoices 2026"));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = await createResp.Content.ReadFromJsonAsync<FolderDto>(JsonOptions);
        Assert.NotNull(created);
        Assert.Equal("Invoices 2026", created!.Name);
        Assert.Equal("invoices-2026", created.Slug);
        Assert.Equal(0, created.DocumentCount);
        Assert.Equal("folder_owner", created.CreatedByUsername);

        // Duplicate name / slug -> 409 Conflict
        var dupResp = await client.PostAsJsonAsync("/api/folders", new CreateFolderRequest("Invoices 2026"));
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);

        // List folders -> 1 item
        var listOne = await client.GetFromJsonAsync<List<FolderDto>>("/api/folders", JsonOptions);
        Assert.NotNull(listOne);
        Assert.Single(listOne!);
        Assert.Equal(created.Id, listOne![0].Id);

        // Delete folder -> 204 No Content
        var delResp = await client.DeleteAsync($"/api/folders/{created.Id}");
        Assert.Equal(HttpStatusCode.NoContent, delResp.StatusCode);

        // Delete missing folder -> 404 Not Found
        var delMissingResp = await client.DeleteAsync($"/api/folders/{created.Id}");
        Assert.Equal(HttpStatusCode.NotFound, delMissingResp.StatusCode);

        // A name in Cyrillic only is as good as any other.
        var cyrillic = await client.PostAsJsonAsync("/api/folders", new CreateFolderRequest("Рачуни"));
        Assert.Equal("racuni", (await cyrillic.Content.ReadFromJsonAsync<FolderDto>(JsonOptions))!.Slug);
    }

    [Fact]
    public async Task Auth_InvalidRegisterInputs_Returns400_AndCamelCaseJsonContract()
    {
        await using var factory = new GlyphLedgerTestFactory();
        using var client = factory.CreateClient();

        // Short username -> 400
        var shortUser = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(
            "ab", "valid@glyphledger.local", "A", "B", "Password123!"));
        Assert.Equal(HttpStatusCode.BadRequest, shortUser.StatusCode);

        // Invalid email -> 400
        var badEmail = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(
            "valid_user", "not-an-email", "A", "B", "Password123!"));
        Assert.Equal(HttpStatusCode.BadRequest, badEmail.StatusCode);

        // Short password -> 400
        var shortPass = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(
            "valid_user", "valid@glyphledger.local", "A", "B", "short"));
        Assert.Equal(HttpStatusCode.BadRequest, shortPass.StatusCode);

        // Valid register -> verify camelCase JSON payload keys
        var okResp = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(
            "camel_user", "camel@glyphledger.local", "Camel", "Case", "Password123!"));
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        var rawJson = await okResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(rawJson.TryGetProperty("accessToken", out _));
        Assert.True(rawJson.TryGetProperty("refreshToken", out _));
        Assert.True(rawJson.TryGetProperty("expiresAtUtc", out _));
        Assert.True(rawJson.TryGetProperty("user", out var userProp));
        Assert.True(userProp.TryGetProperty("firstName", out _));
        Assert.True(userProp.TryGetProperty("lastName", out _));
    }

    [Fact]
    public void DatabaseProvider_PostgresOption_ConfiguresNpgsqlProvider()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Database:Provider"] = "Postgres",
                    ["Database:ConnectionString"] = "Host=localhost;Port=5432;Database=glyphledger_test;Username=postgres;Password=postgres",
                    ["Database:AutoCreate"] = "false",
                    ["Jwt:SigningKey"] = "GlyphLedger-Super-Secret-Test-Signing-Key-2026-AtLeast32Chars!",
                    ["DemoSeed:Enabled"] = "false"
                });
            });
        });

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", db.Database.ProviderName);
    }

    [Fact]
    public void Startup_ProductionWithoutJwtSigningKey_FailsValidation()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Database:AutoCreate"] = "false",
                    ["DemoSeed:Enabled"] = "false"
                });
            });
        });

        var ex = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains("Jwt:SigningKey", ex.Message);
    }

    [Fact]
    public async Task DeleteFolder_CommitsDatabaseBeforeDeletingPhysicalFiles()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"glyphledger-delorder-{Guid.NewGuid():N}.db");
        var tracker = new OrderCheckingFileStorageService();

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
                        ["DemoSeed:Enabled"] = "false"
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.AddSingleton<IFileStorageService>(tracker);
                });
            });

            tracker.SetServices(factory.Services);

            using var client = factory.CreateClient();
            var regResponse = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(
                "del_owner",
                "del@glyphledger.local",
                "Del",
                "Owner",
                "Password123!"));
            Assert.Equal(HttpStatusCode.OK, regResponse.StatusCode);
            var auth = await regResponse.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
            Assert.NotNull(auth);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.AccessToken);

            var folderResp = await client.PostAsJsonAsync("/api/folders", new CreateFolderRequest("Cleanup Test"));
            Assert.Equal(HttpStatusCode.Created, folderResp.StatusCode);
            var folder = await folderResp.Content.ReadFromJsonAsync<FolderDto>(JsonOptions);
            Assert.NotNull(folder);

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
                    FileSizeBytes = 123,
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

            var delResp = await client.DeleteAsync($"/api/folders/{folder!.Id}");
            Assert.Equal(HttpStatusCode.NoContent, delResp.StatusCode);
            Assert.True(tracker.DeleteCalled);
            Assert.True(tracker.FolderAlreadyDeletedFromDbWhenCleanupRan);
            Assert.Equal(docId, tracker.LastDeletedDocumentId);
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

    private sealed class OrderCheckingFileStorageService : IFileStorageService
    {
        private IServiceProvider? _services;
        public bool DeleteCalled { get; private set; }
        public bool FolderAlreadyDeletedFromDbWhenCleanupRan { get; private set; }
        public Guid LastDeletedDocumentId { get; private set; }

        public void SetServices(IServiceProvider services) => _services = services;

        public (bool IsValid, ApiError? Error, string DetectedMimeType) ValidateUpload(
            string fileName, string? contentType, long length, Stream headerStream) =>
            throw new NotImplementedException();

        public Task<string> SaveOriginalAsync(Guid documentId, string extension, Stream content, CancellationToken ct) =>
            throw new NotImplementedException();

        public Task<string> SaveRenderedPagePngAsync(Guid documentId, int pageNumber, byte[] pngBytes, CancellationToken ct) =>
            throw new NotImplementedException();

        public Task<Stream?> OpenReadAsync(string storedRelativePath, CancellationToken ct) =>
            throw new NotImplementedException();

        public async Task DeleteDocumentFilesAsync(Guid documentId, IEnumerable<string> storedPaths, CancellationToken ct)
        {
            DeleteCalled = true;
            LastDeletedDocumentId = documentId;

            using var scope = _services!.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
            FolderAlreadyDeletedFromDbWhenCleanupRan = !await db.Documents.AnyAsync(d => d.Id == documentId, ct);

            // Also verify best-effort exception handling doesn't fail the already-committed HTTP 204
            throw new IOException("Simulated transient storage error after DB commit");
        }
    }
}
