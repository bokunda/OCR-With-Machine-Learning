using GlyphLedger.Domain.Entities;

namespace GlyphLedger.Application.DTOs;

public record CreateApiKeyRequest(string Name);

public record ApiKeyDto(Guid Id, string Name, string Prefix, DateTime CreatedAtUtc, DateTime? LastUsedAtUtc);

/// <summary>The only answer that holds the key itself.</summary>
public record CreatedApiKeyDto(ApiKeyDto Details, string Key);

public record CreateWebhookRequest(string Url);

/// <param name="Deliveries">The latest ones, newest first.</param>
public record WebhookDto(Guid Id, string Url, DateTime CreatedAtUtc, IReadOnlyList<WebhookDeliveryDto> Deliveries);

/// <summary>The only answer that holds the secret.</summary>
public record CreatedWebhookDto(WebhookDto Details, string Secret);

public record WebhookDeliveryDto(
    Guid Id,
    string Event,
    WebhookDeliveryStatus Status,
    int Attempts,
    int? StatusCode,
    string? Error,
    DateTime CreatedAtUtc,
    DateTime? NextAttemptAtUtc);
