using System.Diagnostics;
using System.Reflection;
using Documenta.Infrastructure.Observability;
using Documenta.Web.Auth;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Documenta.Web.Observability;

public sealed class ObservabilityOptions
{
    public const string SectionName = "Observability";

    public string ServiceName { get; set; } = DocumentaTelemetry.ServiceName;
    public string? OtlpEndpoint { get; set; }
    public bool EnableJsonConsole { get; set; }
}

internal static class ObservabilityExtensions
{
    public const string CorrelationIdHeader = "X-Correlation-Id";
    public const string TraceIdHeader = "X-Trace-Id";

    public static WebApplicationBuilder AddDocumentaObservability(this WebApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection(ObservabilityOptions.SectionName).Get<ObservabilityOptions>()
            ?? new ObservabilityOptions();

        var serviceName = Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME")
            ?? (string.IsNullOrWhiteSpace(options.ServiceName) ? DocumentaTelemetry.ServiceName : options.ServiceName);

        var otlpEndpoint = Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT")
            ?? options.OtlpEndpoint;
        var hasOtlp = !string.IsNullOrWhiteSpace(otlpEndpoint) && Uri.TryCreate(otlpEndpoint, UriKind.Absolute, out _);

        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0";
        var environment = builder.Environment.EnvironmentName;

        // Structured logging: JSON console in Production (or when opted in), scoped console in Development
        if (options.EnableJsonConsole || !builder.Environment.IsDevelopment())
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddJsonConsole(json =>
            {
                json.IncludeScopes = true;
                json.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
                json.UseUtcTimestamp = true;
            });
        }
        else
        {
            builder.Logging.AddSimpleConsole(console =>
            {
                console.IncludeScopes = true;
                console.SingleLine = true;
                console.TimestampFormat = "HH:mm:ss ";
            });
        }

        // OpenTelemetry Logging (exports structured logs + TraceId/SpanId to OTel Collector -> Loki)
        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
            logging.ParseStateValues = true;
            logging.SetResourceBuilder(CreateResourceBuilder(serviceName, version, environment));

            if (hasOtlp)
            {
                logging.AddOtlpExporter(otlp => otlp.Endpoint = new Uri(otlpEndpoint!));
            }
        });

        // OpenTelemetry Tracing + Metrics (OTel Collector -> Tempo + Prometheus)
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(rb => ConfigureResource(rb, serviceName, version, environment))
            .WithTracing(tracing =>
            {
                tracing
                    .AddSource(DocumentaTelemetry.ActivitySourceName)
                    .AddSource(DocumentaTelemetry.MongoDiagnosticSourceName)
                    .AddAspNetCoreInstrumentation(asp =>
                    {
                        asp.RecordException = true;
                        asp.Filter = ctx => !IsNoisePath(ctx.Request.Path);
                    })
                    .AddHttpClientInstrumentation(http =>
                    {
                        http.RecordException = true;
                    });

                if (hasOtlp)
                {
                    tracing.AddOtlpExporter(otlp => otlp.Endpoint = new Uri(otlpEndpoint!));
                }
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddMeter(DocumentaTelemetry.MeterName)
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation();

                if (hasOtlp)
                {
                    metrics.AddOtlpExporter(otlp => otlp.Endpoint = new Uri(otlpEndpoint!));
                }
            });

        return builder;
    }

    public static IApplicationBuilder UseDocumentaRequestCorrelation(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            var incoming = context.Request.Headers[CorrelationIdHeader].FirstOrDefault();
            var correlationId = !string.IsNullOrWhiteSpace(incoming) && incoming.Length <= 64
                ? incoming.Trim()
                : Guid.NewGuid().ToString("N");

            var traceId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
            Activity.Current?.SetTag("correlation.id", correlationId);

            context.Response.OnStarting(() =>
            {
                context.Response.Headers.TryAdd(CorrelationIdHeader, correlationId);
                context.Response.Headers.TryAdd(TraceIdHeader, traceId);
                return Task.CompletedTask;
            });

            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Documenta.Http");
            var sw = Stopwatch.StartNew();

            try
            {
                await next().ConfigureAwait(false);
            }
            finally
            {
                sw.Stop();
                if (!IsNoisePath(context.Request.Path))
                {
                    var actor = context.User.Identity?.IsAuthenticated == true
                        ? context.User.ToTenantActorContext()
                        : null;

                    var tenantId = context.Request.RouteValues.TryGetValue("tenantId", out var routeTid)
                        ? routeTid?.ToString()
                        : actor?.TenantId;

                    if (!string.IsNullOrWhiteSpace(tenantId))
                    {
                        Activity.Current?.SetTag("tenant.id", tenantId);
                    }

                    if (actor is not null)
                    {
                        Activity.Current?.SetTag("actor.id", actor.ActorId);
                    }

                    using (logger.BeginScope(new Dictionary<string, object?>
                    {
                        ["CorrelationId"] = correlationId,
                        ["TraceId"] = traceId,
                        ["TenantId"] = tenantId ?? "none",
                        ["ActorId"] = actor?.ActorId ?? "anonymous",
                        ["ContractorOrgId"] = actor?.ContractorOrgId ?? "none"
                    }))
                    {
                        var status = context.Response.StatusCode;
                        if (status >= 500)
                        {
                            logger.LogError(
                                "HTTP {Method} {Path} responded {StatusCode} in {ElapsedMs:0.0}ms",
                                context.Request.Method,
                                context.Request.Path.Value,
                                status,
                                sw.Elapsed.TotalMilliseconds);
                        }
                        else if (status is 401 or 403)
                        {
                            logger.LogWarning(
                                "HTTP {Method} {Path} denied with {StatusCode} in {ElapsedMs:0.0}ms",
                                context.Request.Method,
                                context.Request.Path.Value,
                                status,
                                sw.Elapsed.TotalMilliseconds);
                        }
                        else if (logger.IsEnabled(LogLevel.Information))
                        {
                            logger.LogInformation(
                                "HTTP {Method} {Path} responded {StatusCode} in {ElapsedMs:0.0}ms",
                                context.Request.Method,
                                context.Request.Path.Value,
                                status,
                                sw.Elapsed.TotalMilliseconds);
                        }
                    }
                }
            }
        });
    }

    private static bool IsNoisePath(PathString path) =>
        path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/_framework", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/icons", StringComparison.OrdinalIgnoreCase);

    private static ResourceBuilder CreateResourceBuilder(string serviceName, string version, string environment)
    {
        var rb = ResourceBuilder.CreateDefault();
        ConfigureResource(rb, serviceName, version, environment);
        return rb;
    }

    private static void ConfigureResource(ResourceBuilder rb, string serviceName, string version, string environment)
    {
        rb.AddService(serviceName: serviceName, serviceVersion: version)
            .AddAttributes(
            [
                new KeyValuePair<string, object>("deployment.environment", environment)
            ]);
    }
}
