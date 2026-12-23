using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Documenta.Infrastructure.Observability;

/// <summary>
/// Centralized, zero-dependency .NET OpenTelemetry-compatible tracing and metrics instruments
/// shared across Infrastructure, Domain, Web, and Console.
/// </summary>
public static class DocumentaTelemetry
{
    public const string ServiceName = "documenta-web";
    public const string ActivitySourceName = "Documenta.GatePass";
    public const string MeterName = "Documenta.GatePass";
    public const string MongoDiagnosticSourceName = "MongoDB.Driver.Core.Extensions.DiagnosticSources";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName, "1.0.0");
    public static readonly Meter Meter = new(MeterName, "1.0.0");

    public static readonly Counter<long> EventsAppended =
        Meter.CreateCounter<long>(
            name: "documenta.events.appended",
            unit: "{event}",
            description: "Total domain events appended to the event store.");

    public static readonly Counter<long> GateScans =
        Meter.CreateCounter<long>(
            name: "documenta.gate.scans",
            unit: "{scan}",
            description: "Total physical gate access checks (online and offline-synced).");

    public static readonly Histogram<double> GateScanDurationMs =
        Meter.CreateHistogram<double>(
            name: "documenta.gate.scan.duration",
            unit: "ms",
            description: "Duration of gate access scan evaluation in milliseconds.");

    public static readonly Counter<long> ClearanceEvaluations =
        Meter.CreateCounter<long>(
            name: "documenta.clearance.evaluations",
            unit: "{evaluation}",
            description: "Total deterministic compliance clearance evaluations.");

    public static readonly Counter<long> CredentialTransitions =
        Meter.CreateCounter<long>(
            name: "documenta.credentials.transitions",
            unit: "{transition}",
            description: "Total compliance credential lifecycle transitions (submitted, approved, rejected, revoked).");

    public static readonly Counter<long> SecurityDenied =
        Meter.CreateCounter<long>(
            name: "documenta.security.denied",
            unit: "{denial}",
            description: "Total security and authorization denials (tenant-forbidden, four-eyes, invalid QR).");

    public static readonly Histogram<long> ExpiryAlertsSweepActive =
        Meter.CreateHistogram<long>(
            name: "documenta.expiry.alerts.active",
            unit: "{alert}",
            description: "Active proactive expiry alerts observed per tenant sweep.");

    public static readonly Counter<long> AiPreVerifications =
        Meter.CreateCounter<long>(
            name: "documenta.ai.preverifications",
            unit: "{check}",
            description: "Total AI document pre-verification executions by provider and fallback status.");

    public static readonly Histogram<double> AiPreVerificationDurationMs =
        Meter.CreateHistogram<double>(
            name: "documenta.ai.preverification.duration",
            unit: "ms",
            description: "Duration of AI document pre-verification executions in milliseconds.");

    public static readonly Counter<long> AiTokensConsumed =
        Meter.CreateCounter<long>(
            name: "documenta.ai.tokens.consumed",
            unit: "{token}",
            description: "Total LLM prompt and completion tokens consumed by external BYOAI providers.");

    public static readonly Counter<long> AiTokensSaved =
        Meter.CreateCounter<long>(
            name: "documenta.ai.tokens.saved",
            unit: "{token}",
            description: "Estimated LLM tokens saved via Tier-0 local short-circuit, SHA-256 content cache, PDF text compaction, and quota guards.");

    public static readonly Counter<long> WhatsAppMedia =
        Meter.CreateCounter<long>(
            name: "documenta.whatsapp.media",
            unit: "{message}",
            description: "Inbound WhatsApp media messages by outcome (accepted, rejected-*, duplicate, rate-limited).");

    public static readonly Counter<long> MalwareScans =
        Meter.CreateCounter<long>(
            name: "documenta.scan.results",
            unit: "{scan}",
            description: "Inbound evidence malware scan results by outcome (clean, infected, error).");

    public static readonly Counter<long> EntitlementDenials =
        Meter.CreateCounter<long>(
            name: "documenta.entitlement.denials",
            unit: "{denial}",
            description: "Total feature or quota entitlement denials by kind (feature, quota, pilot-expired).");

    public static void RecordException(Activity? activity, Exception ex)
    {
        if (activity is null)
        {
            return;
        }

        activity.SetStatus(ActivityStatusCode.Error, ex.Message);
        activity.SetTag("exception.type", ex.GetType().FullName);
        activity.SetTag("exception.message", ex.Message);
    }
}
