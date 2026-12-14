using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Domain;

namespace Documenta.Web.Notifications;

public sealed class NotificationOptions
{
    public const string SectionName = "Notifications";

    public bool AllowLoopbackWebhooks { get; set; }
    public int WebhookTimeoutSeconds { get; set; } = 5;
    public int MaxRetries { get; set; } = 3;
    public SmtpNotificationOptions Smtp { get; set; } = new();
}

public sealed class SmtpNotificationOptions
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public bool UseSsl { get; set; } = true;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string FromAddress { get; set; } = "noreply@documenta.local";
    public List<string> AlertRecipients { get; set; } = [];
}

public sealed class CompositeNotificationDispatcher(
    IWebhookStore webhookStore,
    IHttpClientFactory httpClientFactory,
    NotificationOptions options,
    ILogger<CompositeNotificationDispatcher> logger,
    WhatsAppNotificationBridge? whatsAppBridge = null) : INotificationDispatcher
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void ValidateTargetUrl(string targetUrl, bool allowLoopback)
    {
        if (string.IsNullOrWhiteSpace(targetUrl) || !Uri.TryCreate(targetUrl.Trim(), UriKind.Absolute, out var uri))
        {
            throw DomainError.Named("invalid-webhook-url", "TargetUrl must be a valid absolute HTTP(S) URL.");
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw DomainError.Named("invalid-webhook-url", "Only http and https webhook targets are allowed.");
        }

        if (!allowLoopback && (uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)))
        {
            throw DomainError.Named("invalid-webhook-url", "Loopback webhook URLs are disabled by policy.");
        }
    }

    public async Task DispatchAsync(NotificationPayload payload, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var subscriptions = await webhookStore.GetSubscriptionsAsync(payload.TenantId, ct).ConfigureAwait(false);
        var matching = subscriptions
            .Where(s => s.IsActive && (s.Events.Count == 0 || s.Events.Contains(payload.EventType)))
            .ToList();

        var json = JsonSerializer.Serialize(payload, JsonOptions);

        foreach (var sub in matching)
        {
            await DeliverWebhookAsync(sub, payload, json, ct).ConfigureAwait(false);
        }

        if (options.Smtp.Enabled && !string.IsNullOrWhiteSpace(options.Smtp.Host) && options.Smtp.AlertRecipients.Count > 0)
        {
            await SendSmtpBestEffortAsync(payload, ct).ConfigureAwait(false);
        }

        if (whatsAppBridge is not null)
        {
            try
            {
                await whatsAppBridge.NotifyRejectionAsync(payload, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (logger.IsEnabled(LogLevel.Warning))
                {
                    logger.LogWarning(ex, "WhatsApp proactive rejection notification failed for tenant {TenantId}", payload.TenantId);
                }
            }
        }
    }

    private async Task DeliverWebhookAsync(
        WebhookSubscription sub,
        NotificationPayload payload,
        string json,
        CancellationToken ct)
    {
        var maxAttempts = Math.Clamp(options.MaxRetries, 1, 5);
        var signature = WebhookSignatureHelper.ComputeSignatureHeader(sub.SigningSecret, json);
        var deliveryId = Guid.NewGuid();
        int? lastStatus = null;
        string? lastError = null;
        var succeeded = false;
        var attempts = 0;

        var client = httpClientFactory.CreateClient("DocumentaWebhooks");
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.WebhookTimeoutSeconds, 1, 30));

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            attempts = attempt;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, sub.TargetUrl)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                request.Headers.Add(WebhookSignatureHelper.SignatureHeader, signature);
                request.Headers.Add(WebhookSignatureHelper.EventHeader, payload.EventType.ToString());
                request.Headers.Add(WebhookSignatureHelper.DeliveryHeader, deliveryId.ToString("N"));

                using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
                lastStatus = (int)response.StatusCode;
                if (response.IsSuccessStatusCode)
                {
                    succeeded = true;
                    lastError = null;
                    break;
                }

                lastError = $"HTTP {lastStatus} ({response.ReasonPhrase})";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex.Message;
            }

            if (attempt < maxAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), ct).ConfigureAwait(false);
            }
        }

        await webhookStore.RecordDeliveryAsync(new WebhookDeliveryRecord(
            Id: deliveryId,
            TenantId: payload.TenantId,
            SubscriptionId: sub.Id,
            EventType: payload.EventType,
            TargetUrl: sub.TargetUrl,
            StatusCode: lastStatus,
            Success: succeeded,
            AttemptCount: attempts,
            ErrorMessage: lastError,
            DispatchedAtUtc: DateTimeOffset.UtcNow), ct).ConfigureAwait(false);

        if (!succeeded)
        {
            logger.LogWarning(
                "Webhook delivery {DeliveryId} to {TargetUrl} failed after {Attempts} attempt(s): {Error}",
                deliveryId, sub.TargetUrl, attempts, lastError);
        }
    }

    private async Task SendSmtpBestEffortAsync(NotificationPayload payload, CancellationToken ct)
    {
        try
        {
            using var smtp = new SmtpClient(options.Smtp.Host, options.Smtp.Port)
            {
                EnableSsl = options.Smtp.UseSsl
            };
            if (!string.IsNullOrWhiteSpace(options.Smtp.Username))
            {
                smtp.Credentials = new NetworkCredential(options.Smtp.Username, options.Smtp.Password);
            }

            using var message = new MailMessage
            {
                From = new MailAddress(options.Smtp.FromAddress, "Documenta GatePass"),
                Subject = $"[Documenta GatePass · {payload.TenantId}] {payload.Title}",
                Body = $"{payload.Message}\n\nEvent: {payload.EventType}\nTenant: {payload.TenantId}\nTimestamp (UTC): {payload.OccurredAtUtc:O}"
            };
            foreach (var recipient in options.Smtp.AlertRecipients.Where(r => !string.IsNullOrWhiteSpace(r)))
            {
                message.To.Add(recipient.Trim());
            }

            await smtp.SendMailAsync(message, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "SMTP notification delivery failed for tenant {TenantId} event {EventType}.",
                payload.TenantId, payload.EventType);
        }
    }
}
