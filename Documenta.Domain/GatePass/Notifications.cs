using Documenta.Infrastructure.Normalization;
using System.Security.Cryptography;
using System.Text;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public enum NotificationEventType
{
    ExpiryAlertTriggered = 0,
    CredentialApproved = 1,
    CredentialRejected = 2,
    CredentialRevoked = 3,
    GateAccessDenied = 4,
    EmergencyWaiverGranted = 5,
    InvitationCreated = 6,
    EmergencyWaiverRequested = 7,
    EmergencyWaiverDenied = 8
}

public sealed record WebhookSubscription(
    Guid Id,
    string TenantId,
    string Name,
    string TargetUrl,
    string SigningSecret,
    IReadOnlyList<NotificationEventType> Events,
    bool IsActive,
    DateTimeOffset CreatedAtUtc);

public sealed record WebhookSubscriptionView(
    Guid Id,
    string TenantId,
    string Name,
    string TargetUrl,
    IReadOnlyList<NotificationEventType> Events,
    bool IsActive,
    DateTimeOffset CreatedAtUtc);

public sealed record WebhookDeliveryRecord(
    Guid Id,
    string TenantId,
    Guid SubscriptionId,
    NotificationEventType EventType,
    string TargetUrl,
    int? StatusCode,
    bool Success,
    int AttemptCount,
    string? ErrorMessage,
    DateTimeOffset DispatchedAtUtc);

public sealed record NotificationPayload(
    Guid NotificationId,
    string TenantId,
    NotificationEventType EventType,
    string Title,
    string Message,
    string? SubjectId,
    string? ContractorOrgId,
    IReadOnlyDictionary<string, string>? Metadata,
    DateTimeOffset OccurredAtUtc);

public interface INotificationDispatcher
{
    Task DispatchAsync(NotificationPayload payload, CancellationToken ct = default);
}

public sealed class NullNotificationDispatcher : INotificationDispatcher
{
    public static readonly NullNotificationDispatcher Instance = new();
    public Task DispatchAsync(NotificationPayload payload, CancellationToken ct = default) => Task.CompletedTask;
}

public static class WebhookSignatureHelper
{
    public const string SignatureHeader = "X-Documenta-Signature";
    public const string EventHeader = "X-Documenta-Event";
    public const string DeliveryHeader = "X-Documenta-Delivery";

    public static string ComputeSignatureHeader(string signingSecret, string payloadJson)
    {
        var keyBytes = Encoding.UTF8.GetBytes(signingSecret);
        var payloadBytes = Encoding.UTF8.GetBytes(payloadJson);
        var mac = HMACSHA256.HashData(keyBytes, payloadBytes);
        return $"sha256={Convert.ToHexStringLower(mac)}";
    }

    public static bool VerifySignatureHeader(string signingSecret, string payloadJson, string signatureHeader)
    {
        var expected = ComputeSignatureHeader(signingSecret, payloadJson);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(signatureHeader ?? string.Empty));
    }
}

public interface IWebhookStore
{
    Task AddSubscriptionAsync(WebhookSubscription subscription, CancellationToken ct = default);
    Task<IReadOnlyList<WebhookSubscription>> GetSubscriptionsAsync(string tenantId, CancellationToken ct = default);
    Task<bool> DeleteSubscriptionAsync(string tenantId, Guid subscriptionId, CancellationToken ct = default);
    Task RecordDeliveryAsync(WebhookDeliveryRecord delivery, CancellationToken ct = default);
    Task<IReadOnlyList<WebhookDeliveryRecord>> GetDeliveriesAsync(string tenantId, int limit = 100, CancellationToken ct = default);
}

public sealed class InMemoryWebhookStore : IWebhookStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, WebhookSubscription> _subscriptions = [];
    private readonly List<WebhookDeliveryRecord> _deliveries = [];

    public Task AddSubscriptionAsync(WebhookSubscription subscription, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _subscriptions[subscription.Id] = subscription;
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<WebhookSubscription>> GetSubscriptionsAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            IReadOnlyList<WebhookSubscription> list = _subscriptions.Values
                .Where(s => string.Equals(s.TenantId, norm, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.CreatedAtUtc)
                .ToList();
            return Task.FromResult(list);
        }
    }

    public Task<bool> DeleteSubscriptionAsync(string tenantId, Guid subscriptionId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            if (_subscriptions.TryGetValue(subscriptionId, out var sub)
                && string.Equals(sub.TenantId, norm, StringComparison.OrdinalIgnoreCase))
            {
                _subscriptions.Remove(subscriptionId);
                return Task.FromResult(true);
            }
            return Task.FromResult(false);
        }
    }

    public Task RecordDeliveryAsync(WebhookDeliveryRecord delivery, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _deliveries.Add(delivery);
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<WebhookDeliveryRecord>> GetDeliveriesAsync(string tenantId, int limit = 100, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var clamped = Math.Clamp(limit, 1, 500);
        lock (_lock)
        {
            IReadOnlyList<WebhookDeliveryRecord> list = _deliveries
                .Where(d => string.Equals(d.TenantId, norm, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.DispatchedAtUtc)
                .Take(clamped)
                .ToList();
            return Task.FromResult(list);
        }
    }
}

public sealed class MongoWebhookStore(IMongoDatabase database) : IWebhookStore
{
    private readonly IMongoCollection<SubDoc> _subs = database.GetCollection<SubDoc>("gp_webhooks");
    private readonly IMongoCollection<DeliveryDoc> _deliveries = database.GetCollection<DeliveryDoc>("gp_webhook_deliveries");

    private sealed class SubDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string TargetUrl { get; set; } = string.Empty;
        public string SigningSecret { get; set; } = string.Empty;
        public List<NotificationEventType> Events { get; set; } = [];
        public bool IsActive { get; set; } = true;
        public DateTimeOffset CreatedAtUtc { get; set; }

        public WebhookSubscription ToModel() =>
            new(Id, TenantId, Name, TargetUrl, SigningSecret, Events, IsActive, CreatedAtUtc);
    }

    private sealed class DeliveryDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        [BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid SubscriptionId { get; set; }
        public NotificationEventType EventType { get; set; }
        public string TargetUrl { get; set; } = string.Empty;
        public int? StatusCode { get; set; }
        public bool Success { get; set; }
        public int AttemptCount { get; set; }
        public string? ErrorMessage { get; set; }
        public DateTimeOffset DispatchedAtUtc { get; set; }

        public WebhookDeliveryRecord ToModel() =>
            new(Id, TenantId, SubscriptionId, EventType, TargetUrl, StatusCode, Success, AttemptCount, ErrorMessage, DispatchedAtUtc);
    }

    public async Task EnsureIndexesAsync(CancellationToken ct = default)
    {
        await _subs.Indexes.CreateOneAsync(
            new CreateIndexModel<SubDoc>(
                Builders<SubDoc>.IndexKeys.Ascending(x => x.TenantId),
                new CreateIndexOptions { Name = "ix_gp_webhooks_tenant" }),
            cancellationToken: ct).ConfigureAwait(false);

        await _deliveries.Indexes.CreateOneAsync(
            new CreateIndexModel<DeliveryDoc>(
                Builders<DeliveryDoc>.IndexKeys.Ascending(x => x.TenantId).Descending(x => x.DispatchedAtUtc),
                new CreateIndexOptions { Name = "ix_gp_webhook_deliveries_tenant_time" }),
            cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task AddSubscriptionAsync(WebhookSubscription subscription, CancellationToken ct = default)
    {
        await _subs.InsertOneAsync(new SubDoc
        {
            Id = subscription.Id,
            TenantId = SlugNormalizer.Normalize(subscription.TenantId),
            Name = subscription.Name,
            TargetUrl = subscription.TargetUrl,
            SigningSecret = subscription.SigningSecret,
            Events = [.. subscription.Events],
            IsActive = subscription.IsActive,
            CreatedAtUtc = subscription.CreatedAtUtc
        }, cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<WebhookSubscription>> GetSubscriptionsAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var docs = await _subs.Find(x => x.TenantId == norm).SortByDescending(x => x.CreatedAtUtc).ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(d => d.ToModel()).ToList();
    }

    public async Task<bool> DeleteSubscriptionAsync(string tenantId, Guid subscriptionId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var res = await _subs.DeleteOneAsync(x => x.Id == subscriptionId && x.TenantId == norm, ct).ConfigureAwait(false);
        return res.DeletedCount > 0;
    }

    public async Task RecordDeliveryAsync(WebhookDeliveryRecord delivery, CancellationToken ct = default)
    {
        await _deliveries.InsertOneAsync(new DeliveryDoc
        {
            Id = delivery.Id,
            TenantId = SlugNormalizer.Normalize(delivery.TenantId),
            SubscriptionId = delivery.SubscriptionId,
            EventType = delivery.EventType,
            TargetUrl = delivery.TargetUrl,
            StatusCode = delivery.StatusCode,
            Success = delivery.Success,
            AttemptCount = delivery.AttemptCount,
            ErrorMessage = delivery.ErrorMessage,
            DispatchedAtUtc = delivery.DispatchedAtUtc
        }, cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<WebhookDeliveryRecord>> GetDeliveriesAsync(string tenantId, int limit = 100, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var clamped = Math.Clamp(limit, 1, 500);
        var docs = await _deliveries.Find(x => x.TenantId == norm)
            .SortByDescending(x => x.DispatchedAtUtc)
            .Limit(clamped)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return docs.Select(d => d.ToModel()).ToList();
    }
}
