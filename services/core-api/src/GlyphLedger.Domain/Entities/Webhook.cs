namespace GlyphLedger.Domain.Entities;

/// <summary>An address that is told when a document its owner can open was read.</summary>
public class Webhook
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public User? User { get; set; }

    public string Url { get; set; } = string.Empty;

    /// <summary>Signs every delivery, so it has to be kept as it is.</summary>
    public string Secret { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public ICollection<WebhookDelivery> Deliveries { get; set; } = new List<WebhookDelivery>();
}

public enum WebhookDeliveryStatus
{
    Pending,
    Delivered,
    Failed
}

public class WebhookDelivery
{
    public Guid Id { get; set; }
    public Guid WebhookId { get; set; }
    public Webhook? Webhook { get; set; }

    public string Event { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public WebhookDeliveryStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTime NextAttemptAtUtc { get; set; }

    /// <summary>What the last attempt got back, when it got that far.</summary>
    public int? StatusCode { get; set; }

    /// <summary>"blocked_address", "timeout", "connection" or "status"; null after a success.</summary>
    public string? Error { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
