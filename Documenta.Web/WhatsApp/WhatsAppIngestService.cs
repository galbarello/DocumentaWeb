using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Observability;

namespace Documenta.Web;

/// <summary>
/// Processes inbound WhatsApp messages off the webhook thread: idempotency, link/revocation checks,
/// rate limiting, secure media download + validation, and deterministic text commands.
/// </summary>
public sealed class WhatsAppIngestService(
    WhatsAppContactDirectory directory,
    PaymentClearanceEvaluator evaluator,
    IWhatsAppMediaSource mediaSource,
    IMalwareScanner scanner,
    IWhatsAppMessageDeduper deduper,
    WhatsAppRateLimiter limiter,
    IWhatsAppSender sender,
    IConfiguration configuration,
    WhatsAppConversationEngine? conversation = null,
    ITenantPrivacyPolicyStore? privacyPolicies = null,
    IEntitlementEvaluator? entitlements = null)
{
    public async Task HandleAsync(InboundWhatsAppMessage msg, CancellationToken ct = default)
    {
        if (!await deduper.TryMarkFirstSeenAsync(msg.MessageId, ct).ConfigureAwait(false))
        {
            Record("duplicate");
            return;
        }

        var link = await directory.FindActiveAsync(msg.From, ct).ConfigureAwait(false);
        if (link is null)
        {
            if (msg.IsMedia)
            {
                Record("rejected-not-linked");
            }

            await sender.SendTextAsync(msg.From, WhatsAppConcierge.NotLinkedText("es"), ct).ConfigureAwait(false);
            return;
        }

        var reply = msg.IsMedia
            ? await HandleMediaAsync(link, msg, ct).ConfigureAwait(false)
            : await HandleTextAsync(link, msg.Text, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(reply))
        {
            var postSession = conversation is not null
                ? await conversation.GetSessionAsync(link.Phone, ct).ConfigureAwait(false)
                : null;
            if (postSession?.Step == WhatsAppSessionStep.AwaitingWaiverEscalation)
            {
                await sender.SendInteractiveButtonsAsync(
                    msg.From,
                    reply,
                    WhatsAppPrompts.WaiverEscalationButtons(link.Locale),
                    ct).ConfigureAwait(false);
            }
            else
            {
                await sender.SendTextAsync(msg.From, reply, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<string> HandleMediaAsync(WhatsAppContactLink link, InboundWhatsAppMessage msg, CancellationToken ct)
    {
        if (!limiter.TryAcquire(link.Phone))
        {
            Record("rate-limited");
            return WhatsAppConcierge.RateLimitedText(link.Locale);
        }

        var portal = configuration["WhatsApp:PortalUrl"] ?? "https://app.documenta.example/contractor";
        if (entitlements is not null && !await entitlements.TryConsumeWhatsAppConvAsync(link.TenantId, ct: ct).ConfigureAwait(false))
        {
            Record("rejected-entitlement-quota");
            return WhatsAppPrompts.WhatsAppEntitlementQuotaText(link.Locale, portal);
        }

        if (privacyPolicies is not null)
        {
            var policy = await privacyPolicies.GetOrDefaultAsync(link.TenantId, ct).ConfigureAwait(false);
            if (policy.BlockAllWhatsAppMedia
                || (policy.WhatsAppLinkOnlyForSensitivePii
                    && (policy.MatchesSensitivePii(msg.FileName) || policy.MatchesSensitivePii(msg.Caption))))
            {
                Record("rejected-pii-link-only");
                return WhatsAppPrompts.SensitivePiiLinkOnlyText(link.Locale, portal);
            }
        }

        var fetched = await mediaSource.FetchAsync(msg.MediaId ?? string.Empty, ct).ConfigureAwait(false);
        if (!fetched.Success)
        {
            Record("rejected-" + fetched.RejectCode);
            return WhatsAppConcierge.MediaRejectedText(link.Locale, fetched.RejectCode ?? "download-error");
        }

        if (!await scanner.IsCleanAsync(fetched.Bytes, ct).ConfigureAwait(false))
        {
            Record("rejected-malware");
            return WhatsAppConcierge.MediaRejectedText(link.Locale, "malware");
        }

        if (privacyPolicies is not null)
        {
            var policy = await privacyPolicies.GetOrDefaultAsync(link.TenantId, ct).ConfigureAwait(false);
            if (policy.WhatsAppLinkOnlyForSensitivePii)
            {
                var extractedText = Ai.PdfTextExtractor.ExtractText(fetched.Bytes, fetched.ContentType);
                if (policy.MatchesSensitivePii(extractedText))
                {
                    Record("rejected-pii-link-only");
                    return WhatsAppPrompts.SensitivePiiLinkOnlyText(link.Locale, portal);
                }
            }
        }

        Record("accepted");
        return await OnMediaAcceptedAsync(link, msg, fetched, ct).ConfigureAwait(false);
    }

    /// <summary>Starts the conversational submit flow when wired; falls back to portal link otherwise.</summary>
    private async Task<string> OnMediaAcceptedAsync(WhatsAppContactLink link, InboundWhatsAppMessage msg, MediaFetchResult media, CancellationToken ct)
    {
        if (conversation is not null)
        {
            return await conversation.StartFromMediaAsync(link, msg, media, ct: ct).ConfigureAwait(false);
        }

        var portal = configuration["WhatsApp:PortalUrl"] ?? "https://app.documenta.example/contractor";
        return WhatsAppConcierge.MediaReceivedText(link.Locale, portal);
    }

    private async Task<string> HandleTextAsync(WhatsAppContactLink link, string? text, CancellationToken ct)
    {
        if (conversation is not null)
        {
            var activeSession = await conversation.GetSessionAsync(link.Phone, ct).ConfigureAwait(false);
            if (activeSession is not null)
            {
                return await conversation.ContinueFromTextAsync(link, activeSession, text, ct: ct).ConfigureAwait(false);
            }
        }

        var portal = configuration["WhatsApp:PortalUrl"] ?? "https://app.documenta.example/contractor";
        switch (WhatsAppConcierge.Route(text))
        {
            case WhatsAppIntent.Qr:
                return WhatsAppConcierge.QrText(link.Locale, portal);
            case WhatsAppIntent.Status:
                return WhatsAppConcierge.StatusText(link.Locale,
                    await evaluator.EvaluateAsync(link.TenantId, link.ContractorOrgId, ct: ct).ConfigureAwait(false));
            case WhatsAppIntent.DueDates:
                return WhatsAppConcierge.DueText(link.Locale,
                    await evaluator.EvaluateAsync(link.TenantId, link.ContractorOrgId, ct: ct).ConfigureAwait(false));
            default:
                return WhatsAppConcierge.HelpText(link.Locale);
        }
    }

    private static void Record(string outcome) =>
        DocumentaTelemetry.WhatsAppMedia.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}

/// <summary>Drains <see cref="WhatsAppIngestQueue"/> sequentially (keeps per-phone ordering).</summary>
public sealed class WhatsAppIngestWorker(
    WhatsAppIngestQueue queue,
    WhatsAppIngestService service,
    ILogger<WhatsAppIngestWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var msg in queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await service.HandleAsync(msg, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "WhatsApp ingest failed for message {MessageId}", msg.MessageId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful host shutdown.
        }
    }
}
