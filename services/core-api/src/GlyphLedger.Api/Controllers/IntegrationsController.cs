using GlyphLedger.Api.Background;
using GlyphLedger.Api.RateLimiting;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Auth;
using GlyphLedger.Infrastructure.Persistence;
using GlyphLedger.Infrastructure.Seeding;
using GlyphLedger.Infrastructure.Webhooks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Controllers;

/// <summary>API keys and webhooks of the signed-in person. An API key cannot be used here.</summary>
[Route("api/account")]
public sealed class IntegrationsController(
    GlyphLedgerDbContext db,
    IDocumentLockTracker lockTracker,
    WebhookSignal webhookSignal) : ApiControllerBase(db, lockTracker)
{
    private const int MaxKeys = 10;
    private const int MaxWebhooks = 3;
    private const int ShownDeliveries = 10;

    [HttpGet("keys")]
    public async Task<ActionResult<IReadOnlyList<ApiKeyDto>>> GetKeys(CancellationToken ct)
    {
        var userId = CurrentUserId;
        return Ok(await Db.ApiKeys
            .Where(k => k.UserId == userId)
            .OrderBy(k => k.CreatedAtUtc)
            .Select(k => new ApiKeyDto(k.Id, k.Name, k.Prefix, k.CreatedAtUtc, k.LastUsedAtUtc))
            .ToListAsync(ct));
    }

    /// <summary>The answer holds the key. It cannot be read again.</summary>
    [HttpPost("keys")]
    [EnableRateLimiting(RateLimitPolicies.Integrations)]
    public async Task<ActionResult<CreatedApiKeyDto>> CreateKey([FromBody] CreateApiKeyRequest request, CancellationToken ct)
    {
        var (user, problem) = await GetOwnAccountAsync(ct);
        if (user is null)
        {
            return problem!;
        }

        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > 60)
        {
            return BadRequest(ApiErrors.ApiKeyNameInvalid);
        }

        if (await Db.ApiKeys.CountAsync(k => k.UserId == user.Id, ct) >= MaxKeys)
        {
            return Conflict(ApiErrors.TooManyApiKeys(MaxKeys));
        }

        var secret = Secrets.Create(Secrets.ApiKeyPrefix);
        var key = new ApiKey
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Name = name,
            Prefix = secret[..(Secrets.ApiKeyPrefix.Length + 6)],
            KeyHash = Secrets.Hash(secret),
            CreatedAtUtc = DateTime.UtcNow
        };
        Db.ApiKeys.Add(key);
        await Db.SaveChangesAsync(ct);
        return Ok(new CreatedApiKeyDto(new ApiKeyDto(key.Id, key.Name, key.Prefix, key.CreatedAtUtc, null), secret));
    }

    /// <summary>The key stops working at once.</summary>
    [HttpDelete("keys/{id:guid}")]
    public async Task<IActionResult> RevokeKey(Guid id, CancellationToken ct)
    {
        var userId = CurrentUserId;
        return await Db.ApiKeys.Where(k => k.Id == id && k.UserId == userId).ExecuteDeleteAsync(ct) == 0
            ? NotFound()
            : NoContent();
    }

    [HttpGet("webhooks")]
    public async Task<ActionResult<IReadOnlyList<WebhookDto>>> GetWebhooks(CancellationToken ct)
    {
        var userId = CurrentUserId;
        return Ok(await Db.Webhooks
            .Where(w => w.UserId == userId)
            .OrderBy(w => w.CreatedAtUtc)
            .Select(w => new WebhookDto(
                w.Id,
                w.Url,
                w.CreatedAtUtc,
                w.Deliveries
                    .OrderByDescending(d => d.CreatedAtUtc)
                    .Take(ShownDeliveries)
                    .Select(d => new WebhookDeliveryDto(
                        d.Id,
                        d.Event,
                        d.Status,
                        d.Attempts,
                        d.StatusCode,
                        d.Error,
                        d.CreatedAtUtc,
                        d.Status == WebhookDeliveryStatus.Pending ? d.NextAttemptAtUtc : null))
                    .ToList()))
            .ToListAsync(ct));
    }

    /// <summary>The answer holds the secret that signs every delivery. It cannot be read again.</summary>
    [HttpPost("webhooks")]
    [EnableRateLimiting(RateLimitPolicies.Integrations)]
    public async Task<ActionResult<CreatedWebhookDto>> CreateWebhook([FromBody] CreateWebhookRequest request, CancellationToken ct)
    {
        var (user, problem) = await GetOwnAccountAsync(ct);
        if (user is null)
        {
            return problem!;
        }

        var url = request.Url?.Trim();
        if (!WebhookSender.IsAcceptableUrl(url))
        {
            return BadRequest(ApiErrors.WebhookUrlInvalid);
        }

        if (await Db.Webhooks.CountAsync(w => w.UserId == user.Id, ct) >= MaxWebhooks)
        {
            return Conflict(ApiErrors.TooManyWebhooks(MaxWebhooks));
        }

        var webhook = new Webhook
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Url = url!,
            Secret = Secrets.Create(Secrets.WebhookPrefix),
            CreatedAtUtc = DateTime.UtcNow
        };
        Db.Webhooks.Add(webhook);
        await Db.SaveChangesAsync(ct);
        return Ok(new CreatedWebhookDto(new WebhookDto(webhook.Id, webhook.Url, webhook.CreatedAtUtc, []), webhook.Secret));
    }

    [HttpDelete("webhooks/{id:guid}")]
    public async Task<IActionResult> DeleteWebhook(Guid id, CancellationToken ct)
    {
        var userId = CurrentUserId;
        return await Db.Webhooks.Where(w => w.Id == id && w.UserId == userId).ExecuteDeleteAsync(ct) == 0
            ? NotFound()
            : NoContent();
    }

    /// <summary>Sends a "test" event, so the receiver can be checked without uploading anything.</summary>
    [HttpPost("webhooks/{id:guid}/test")]
    [EnableRateLimiting(RateLimitPolicies.Integrations)]
    public async Task<IActionResult> TestWebhook(Guid id, CancellationToken ct)
    {
        var userId = CurrentUserId;
        if (!await Db.Webhooks.AnyAsync(w => w.Id == id && w.UserId == userId, ct))
        {
            return NotFound();
        }

        Db.WebhookDeliveries.Add(WebhookOutbox.CreateTest(id));
        await Db.SaveChangesAsync(ct);
        webhookSignal.Notify();
        return Accepted();
    }

    /// <summary>The demo account is shared, so a key to it would be a key to what every visitor does there.</summary>
    private async Task<(User? User, ActionResult? Problem)> GetOwnAccountAsync(CancellationToken ct)
    {
        var user = await GetCurrentUserAsync(ct);
        return user is null ? (null, Unauthorized())
            : DemoDataSeeder.IsDemoAccount(user)
                ? (null, StatusCode(StatusCodes.Status403Forbidden, ApiErrors.DemoAccount))
                : (user, null);
    }
}
