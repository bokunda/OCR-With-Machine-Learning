using System.Threading.Channels;

namespace GlyphLedger.Infrastructure.Documents;

/// <summary>
/// Hands document ids to the background worker. The database status is the source of truth:
/// anything lost here in a restart is picked up again because it is still Pending or Processing.
/// </summary>
public sealed class DocumentProcessingQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>();

    public void Enqueue(Guid documentId) => _channel.Writer.TryWrite(documentId);

    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}
