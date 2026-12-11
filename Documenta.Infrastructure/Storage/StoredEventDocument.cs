using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Documenta.Infrastructure.Storage;

public sealed class StoredEventDocument
{
    [BsonId]
    public ObjectId Id { get; set; }

    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid AggregateId { get; set; }

    public int Version { get; set; }

    public string EventType { get; set; } = string.Empty;

    public string Payload { get; set; } = string.Empty;

    public DateTimeOffset TimestampUtc { get; set; }
}
