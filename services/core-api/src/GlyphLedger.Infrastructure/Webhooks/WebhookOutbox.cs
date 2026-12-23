using System.Text.Json;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Infrastructure.Webhooks;

/// <summary>
/// Writes down what has to be sent, next to the change it is about, so that nothing is lost when the server restarts.
/// </summary>
public static class WebhookOutbox
{
    public const string DocumentReady = "document.ready";
    public const string DocumentFailed = "document.failed";
    public const string Test = "test";

    /// <summary>Adds a delivery for everyone who can open the document and has a webhook. The caller saves.</summary>
    public static async Task StageAsync(
        GlyphLedgerDbContext db, string eventName, Document doc, DocumentStatus status, CancellationToken ct)
    {
        var webhookIds = await db.Webhooks
            .Where(w => db.Folders.Any(f => f.Id == doc.FolderId
                && (f.CreatedByUserId == w.UserId || f.Members.Any(m => m.UserId == w.UserId))))
            .Select(w => w.Id)
            .ToListAsync(ct);

        // Only what is needed to ask for the rest: the document itself never leaves this way.
        var payload = JsonSerializer.Serialize(new
        {
            @event = eventName,
            documentId = doc.Id,
            type = (doc.ConfirmedType ?? doc.PredictedType).ToString(),
            status = status.ToString()
        });
        db.WebhookDeliveries.AddRange(webhookIds.Select(id => Create(id, eventName, payload)));
    }

    public static WebhookDelivery CreateTest(Guid webhookId) =>
        Create(webhookId, Test, JsonSerializer.Serialize(new { @event = Test }));

    private static WebhookDelivery Create(Guid webhookId, string eventName, string payload)
    {
        var now = DateTime.UtcNow;
        return new WebhookDelivery
        {
            Id = Guid.NewGuid(),
            WebhookId = webhookId,
            Event = eventName,
            Payload = payload,
            CreatedAtUtc = now,
            NextAttemptAtUtc = now
        };
    }
}
