using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GlyphLedger.Api.Auth;
using GlyphLedger.Api.Background;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Persistence;
using GlyphLedger.Infrastructure.Webhooks;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GlyphLedger.Tests;

/// <summary>API keys and webhooks.</summary>
public partial class DocumentsAndLockingTests
{
    private sealed record ReceivedWebhook(string Event, string Delivery, string Signature, string Body);

    private sealed class WebhookReceiver : HttpMessageHandler
    {
        public ConcurrentQueue<ReceivedWebhook> Received { get; } = new();
        public HttpStatusCode Answer { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string Header(string name) => request.Headers.GetValues(name).Single();
            Received.Enqueue(new ReceivedWebhook(
                Header("X-GlyphLedger-Event"),
                Header("X-GlyphLedger-Delivery"),
                Header("X-GlyphLedger-Signature"),
                await request.Content!.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(Answer);
        }
    }

    private static async Task<CreatedApiKeyDto> CreateKeyAsync(HttpClient client, string name = "Script")
    {
        var response = await client.PostAsJsonAsync("/api/account/keys", new { name });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreatedApiKeyDto>(JsonOptions))!;
    }

    private static async Task<WebhookDeliveryDto> WaitForDeliveryAsync(HttpClient client, Func<WebhookDeliveryDto, bool> until)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var webhooks = await client.GetFromJsonAsync<List<WebhookDto>>("/api/account/webhooks", JsonOptions);
            if (webhooks!.SelectMany(w => w.Deliveries).FirstOrDefault(until) is { } delivery)
            {
                return delivery;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("The delivery never got there.");
    }

    [Fact]
    public async Task ApiKey_WorksWithDocuments_UntilItIsRevoked()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("keyowner", "keyowner@glyphledger.local");
        var folder = await harness.CreateFolderAsync("Mine");
        var doc = await UploadReadingAsync(harness, folder.Id, ("Račun za struju", 0.99));
        var created = await CreateKeyAsync(harness.Client);
        Assert.StartsWith(created.Details.Prefix, created.Key);

        await harness.RegisterAndAuthenticateAsync("keystranger", "keystranger@glyphledger.local");
        var foreign = await harness.CreateFolderAsync("Not yours");

        using var program = harness.CreateClient();
        program.DefaultRequestHeaders.Add("X-Api-Key", created.Key);
        var folders = await program.GetFromJsonAsync<List<FolderDto>>("/api/folders", JsonOptions);
        Assert.Equal("Mine", Assert.Single(folders!).Name);
        Assert.Equal(doc.Id, (await program.GetFromJsonAsync<DocumentDetailDto>($"/api/documents/{doc.Id}", JsonOptions))!.Id);
        Assert.Contains("struju", await program.GetStringAsync($"/api/documents/{doc.Id}/export?format=txt"));
        Assert.Contains("struju", await program.GetStringAsync("/api/search?q=struju"));
        Assert.Equal(HttpStatusCode.NotFound, (await program.GetAsync($"/api/folders/{foreign.Id}/documents")).StatusCode);

        // A key must not be able to widen its own power.
        Assert.Equal(HttpStatusCode.Unauthorized, (await program.GetAsync("/api/account/keys")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await program.PostAsJsonAsync("/api/account/keys", new { name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await program.PostAsJsonAsync(
            $"/api/folders/{folder.Id}/members", new { usernameOrEmail = "keystranger" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await program.PostAsJsonAsync(
            $"/api/documents/{doc.Id}/confirm-type", new { confirmedType = "Form" })).StatusCode);

        // Another person cannot see or revoke it; its owner can.
        Assert.Empty((await harness.Client.GetFromJsonAsync<List<ApiKeyDto>>("/api/account/keys", JsonOptions))!);
        var keyPath = $"/api/account/keys/{created.Details.Id}";
        Assert.Equal(HttpStatusCode.NotFound, (await harness.Client.DeleteAsync(keyPath)).StatusCode);
        var login = await harness.Client.PostAsJsonAsync(
            "/api/auth/login", new { usernameOrEmail = "keyowner", password = "Password123!" });
        harness.Client.DefaultRequestHeaders.Authorization =
            new("Bearer", (await login.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions))!.AccessToken);
        var listed = Assert.Single((await harness.Client.GetFromJsonAsync<List<ApiKeyDto>>("/api/account/keys", JsonOptions))!);
        Assert.NotNull(listed.LastUsedAtUtc);
        Assert.Equal(HttpStatusCode.NoContent, (await harness.Client.DeleteAsync(keyPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await program.GetAsync("/api/folders")).StatusCode);

        using var scope = harness.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>().ApiKeys.ToListAsync());
    }

    [Fact]
    public async Task ApiKeys_OpenOnlyTheseEndpoints()
    {
        await using var harness = await TestHarness.CreateAsync();
        var open = harness.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<AllowApiKeyAttribute>() is not null)
            .Select(e => $"{e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods[0]} {e.RoutePattern.RawText}")
            .Order(StringComparer.Ordinal);
        Assert.Equal(
            [
                "DELETE api/documents/{id:guid}",
                "DELETE api/folders/{id:guid}",
                "GET api/documents/{id:guid}",
                "GET api/documents/{id:guid}/export",
                "GET api/documents/{id:guid}/pages/{pageNumber:int}/image",
                "GET api/folders",
                "GET api/folders/{folderId:guid}/documents",
                "GET api/folders/{id:guid}/export",
                "GET api/search",
                "POST api/documents",
                "POST api/documents/{id:guid}/reanalyze",
                "POST api/folders",
                "PUT api/documents/{id:guid}/fields",
                "PUT api/documents/{id:guid}/lines"
            ],
            open);
    }

    [Fact]
    public async Task Webhook_TellsWhoeverCanOpenTheDocument_Signed_AndWithoutItsContent()
    {
        var receiver = new WebhookReceiver();
        await using var harness = await TestHarness.CreateAsync(receiver);
        await harness.RegisterAndAuthenticateAsync("hookother", "hookother@glyphledger.local");
        (await harness.Client.PostAsJsonAsync("/api/account/webhooks", new { url = "https://other.example.com/x" }))
            .EnsureSuccessStatusCode();
        await harness.RegisterAndAuthenticateAsync("hookowner", "hookowner@glyphledger.local");
        var refused = await harness.Client.PostAsJsonAsync("/api/account/webhooks", new { url = "https://127.0.0.1/x" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var response = await harness.Client.PostAsJsonAsync(
            "/api/account/webhooks", new { url = "https://hooks.example.com/in?token=1" });
        var webhook = (await response.Content.ReadFromJsonAsync<CreatedWebhookDto>(JsonOptions))!;
        var folder = await harness.CreateFolderAsync("Hooks");
        var doc = await UploadReadingAsync(harness, folder.Id, ("Poverljivo", 0.99));

        var delivered = await WaitForDeliveryAsync(harness.Client, d => d.Status == WebhookDeliveryStatus.Delivered);
        Assert.Equal(("document.ready", 1, 200), (delivered.Event, delivered.Attempts, delivered.StatusCode));
        var message = Assert.Single(receiver.Received);
        Assert.Equal(delivered.Id.ToString(), message.Delivery);
        var body = JsonDocument.Parse(message.Body).RootElement;
        Assert.Equal(["event", "documentId", "type", "status"], body.EnumerateObject().Select(p => p.Name));
        Assert.Equal(doc.Id, body.GetProperty("documentId").GetGuid());
        Assert.Equal("Ready", body.GetProperty("status").GetString());

        // The way docs/API.md tells receivers to check it.
        var parts = message.Signature.Split(',').Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1]);
        var expected = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(webhook.Secret), Encoding.UTF8.GetBytes($"{parts["t"]}.{message.Body}"));
        Assert.Equal(Convert.ToHexStringLower(expected), parts["v1"]);
    }

    [Fact]
    public async Task Webhook_IsTriedAgain_AndGivenUpInTheEnd()
    {
        var receiver = new WebhookReceiver { Answer = HttpStatusCode.InternalServerError };
        await using var harness = await TestHarness.CreateAsync(receiver);
        await harness.RegisterAndAuthenticateAsync("hookretry", "hookretry@glyphledger.local");
        var response = await harness.Client.PostAsJsonAsync("/api/account/webhooks", new { url = "https://hooks.example.com/" });
        var webhook = (await response.Content.ReadFromJsonAsync<CreatedWebhookDto>(JsonOptions))!.Details;
        (await harness.Client.PostAsync($"/api/account/webhooks/{webhook.Id}/test", null)).EnsureSuccessStatusCode();

        for (var attempt = 1; attempt <= WebhookWorker.RetryDelays.Count + 1; attempt++)
        {
            var tried = await WaitForDeliveryAsync(harness.Client, d => d.Attempts == attempt);
            Assert.Equal(("test", "status", 500), (tried.Event, tried.Error, tried.StatusCode));
            var isLast = attempt > WebhookWorker.RetryDelays.Count;
            Assert.Equal(isLast ? WebhookDeliveryStatus.Failed : WebhookDeliveryStatus.Pending, tried.Status);
            if (!isLast)
            {
                var wait = tried.NextAttemptAtUtc!.Value - DateTime.UtcNow;
                Assert.InRange(wait, WebhookWorker.RetryDelays[attempt - 1] - TimeSpan.FromSeconds(30), WebhookWorker.RetryDelays[attempt - 1]);
            }

            using var scope = harness.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>().WebhookDeliveries
                .ExecuteUpdateAsync(set => set.SetProperty(d => d.NextAttemptAtUtc, DateTime.UtcNow.AddSeconds(-1)));
            harness.Services.GetRequiredService<WebhookSignal>().Notify();
        }

        Assert.Equal(6, receiver.Received.Count);
        Assert.Single(receiver.Received.Select(r => r.Delivery).Distinct());
    }

    [Fact]
    public async Task DemoAccount_GetsNoKeysOrWebhooks()
    {
        await using var harness = await TestHarness.CreateAsync();
        await harness.RegisterAndAuthenticateAsync("demo", "demo@glyphledger.local");
        var key = await harness.Client.PostAsJsonAsync("/api/account/keys", new { name = "x" });
        var webhook = await harness.Client.PostAsJsonAsync("/api/account/webhooks", new { url = "https://hooks.example.com/" });
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (key.StatusCode, webhook.StatusCode));
    }

    [Theory]
    [InlineData("93.184.216.34", true)]
    [InlineData("2606:4700::1111", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.17.0.1", false)]
    [InlineData("172.32.0.1", true)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:93.184.216.34", true)]
    [InlineData("fd00::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("64:ff9b::7f00:1", false)]
    [InlineData("2002:7f00:1::", false)]
    public void PublicAddresses_AreToldFromPrivateOnes(string address, bool isPublic) =>
        Assert.Equal(isPublic, PublicAddress.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("https://hooks.example.com/path?x=1", true)]
    [InlineData("http://hooks.example.com/", false)]
    [InlineData("https://hooks.example.com:8443/", false)]
    [InlineData("https://user:pass@hooks.example.com/", false)]
    [InlineData("https://localhost/", false)]
    [InlineData("https://core-api/", false)]
    [InlineData("https://127.0.0.1/", false)]
    [InlineData("https://2130706433/", false)]
    [InlineData("https://0x7f.1/", false)]
    [InlineData("https://[::1]/", false)]
    [InlineData("https://[::ffff:10.0.0.1]/", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("hooks.example.com", false)]
    [InlineData(null, false)]
    public void WebhookAddresses_MustBePublicHttps(string? url, bool isAcceptable) =>
        Assert.Equal(isAcceptable, WebhookSender.IsAcceptableUrl(url));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("93.184.216.34", "10.0.0.5")]
    public async Task Webhook_NeverConnects_WhenANameLeadsInside(params string[] addresses)
    {
        using var handler = WebhookSender.CreateHandler(
            (_, _) => Task.FromResult(addresses.Select(IPAddress.Parse).ToArray()));
        using var client = new HttpClient(handler);
        var result = await new WebhookSender(client).SendAsync(
            "https://hooks.example.com/", "secret", "test", Guid.NewGuid(), "{}", CancellationToken.None);
        Assert.Equal(new WebhookResult(null, "blocked_address"), result);
    }

    [Fact]
    public async Task Webhook_ChecksWhatDnsReallySays()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var handler = WebhookSender.CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
        using var client = new HttpClient(handler);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"https://localhost:{port}/"));

        Assert.IsType<BlockedAddressException>(ex.InnerException);
        Assert.False(listener.Pending());
    }
}
