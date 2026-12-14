using System.Collections.Concurrent;
using System.Threading.Channels;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Web;

public sealed record InboundWhatsAppMessage(
    string MessageId,
    string From,
    string Type,
    string? Text,
    string? MediaId = null,
    string? MimeType = null,
    string? FileName = null,
    string? Caption = null)
{
    public bool IsMedia => Type is "image" or "document";
}

/// <summary>Bounded single-consumer queue: preserves per-phone ordering and keeps webhook latency low.</summary>
public sealed class WhatsAppIngestQueue(int capacity = 256)
{
    private readonly Channel<InboundWhatsAppMessage> _channel = Channel.CreateBounded<InboundWhatsAppMessage>(
        new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    public bool TryEnqueue(InboundWhatsAppMessage message) => _channel.Writer.TryWrite(message);

    public ChannelReader<InboundWhatsAppMessage> Reader => _channel.Reader;
}

public interface IWhatsAppMessageDeduper
{
    /// <summary>Returns true the first time a message id is seen; false for retries/duplicates.</summary>
    Task<bool> TryMarkFirstSeenAsync(string messageId, CancellationToken ct = default);
}

public sealed class InMemoryWhatsAppMessageDeduper : IWhatsAppMessageDeduper
{
    private const int MaxEntries = 50_000;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);

    public Task<bool> TryMarkFirstSeenAsync(string messageId, CancellationToken ct = default)
    {
        if (_seen.Count > MaxEntries)
        {
            var cutoff = DateTimeOffset.UtcNow.AddDays(-1);
            foreach (var kv in _seen.Where(k => k.Value < cutoff).ToList())
            {
                _seen.TryRemove(kv.Key, out _);
            }
        }

        return Task.FromResult(_seen.TryAdd(messageId, DateTimeOffset.UtcNow));
    }
}

public sealed class MongoWhatsAppMessageDeduper(IMongoDatabase database) : IWhatsAppMessageDeduper
{
    private readonly IMongoCollection<SeenDoc> _collection = database.GetCollection<SeenDoc>("gp_whatsapp_seen");
    private int _indexed;

    [BsonIgnoreExtraElements]
    private sealed class SeenDoc
    {
        [BsonId]
        public string MessageId { get; set; } = string.Empty;
        public DateTime CreatedAtUtc { get; set; }
    }

    public async Task<bool> TryMarkFirstSeenAsync(string messageId, CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _indexed, 1) == 0)
        {
            await _collection.Indexes.CreateOneAsync(
                new CreateIndexModel<SeenDoc>(
                    Builders<SeenDoc>.IndexKeys.Ascending(d => d.CreatedAtUtc),
                    new CreateIndexOptions { ExpireAfter = TimeSpan.FromDays(7) }),
                cancellationToken: ct).ConfigureAwait(false);
        }

        try
        {
            await _collection.InsertOneAsync(new SeenDoc { MessageId = messageId, CreatedAtUtc = DateTime.UtcNow }, cancellationToken: ct).ConfigureAwait(false);
            return true;
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }
}

/// <summary>Per-phone sliding-window limiter for inbound media.</summary>
public sealed class WhatsAppRateLimiter(int maxPerWindow = 10, TimeSpan? window = null)
{
    private readonly TimeSpan _window = window ?? TimeSpan.FromHours(1);
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _hits = new(StringComparer.Ordinal);

    public bool TryAcquire(string phone, DateTimeOffset? now = null)
    {
        var t = now ?? DateTimeOffset.UtcNow;
        var q = _hits.GetOrAdd(phone, _ => new Queue<DateTimeOffset>());
        lock (q)
        {
            while (q.Count > 0 && t - q.Peek() > _window)
            {
                q.Dequeue();
            }

            if (q.Count >= maxPerWindow)
            {
                return false;
            }

            q.Enqueue(t);
            return true;
        }
    }
}
