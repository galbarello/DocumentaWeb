using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Web;
using Documenta.Web.Ai;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Documenta.Tests;

[TestFixture]
public class AiTokenOptimizationTests
{
    private const string TenantId = "acme-plant";

    private static readonly TenantActorContext HostAdmin = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    [Test]
    public async Task TokenBenchmark_ReducesLlmTokenExpenditureByOver60PercentAcrossRealisticLatamWorkload()
    {
        // Build realistic multi-page binary PDFs with embedded text & insurance clauses
        var arArtPdf = BuildMultiPageCertificatePdf(
            policyNo: "ART-AR-2026-9001",
            taxId: "CUIT: 20-30123456-3",
            validUntil: "2028-11-30",
            extraHeader: "Poliza ART con Clausula de No Repeticion vigente",
            pageCount: 5);

        var clF30Pdf = BuildMultiPageCertificatePdf(
            policyNo: "F30-CL-2026-11",
            taxId: "RUT: 12.344.678-K",
            validUntil: "2028-12-15",
            extraHeader: "Certificado F30 Ley 20.123 Subcontratacion Sin Multas",
            pageCount: 4);

        var mismatchPdf = BuildMultiPageCertificatePdf(
            policyNo: "POL-ACTUAL-8888",
            taxId: "CUIT: 20-30123456-3",
            validUntil: "2028-10-20",
            extraHeader: "Certificado Seguro Responsabilidad Civil",
            pageCount: 5);

        var scannedJpeg = new byte[4800];
        scannedJpeg[0] = 0xFF;
        scannedJpeg[1] = 0xD8;
        scannedJpeg[2] = 0xFF;
        scannedJpeg[3] = 0xE0;

        // 20-document mixed batch:
        // - 8 clean digital multi-page PDFs (AR ART & CL F30 across contractors)
        // - 5 re-uploads / shared company-level certs (identical bytes across workers/sites)
        // - 4 digital multi-page PDFs with declared-vs-extracted mismatch (escalates to LLM with Text-First PDF compaction!)
        // - 3 scanned JPEG photos (routes to Vision LLM; 2 unique + 1 shared re-check)
        var batch = new List<DocumentPreVerificationRequest>();
        for (var i = 0; i < 4; i++)
        {
            batch.Add(new DocumentPreVerificationRequest(
                Guid.NewGuid(), TenantId, "AR-ART-NOREP", $"art-{i}.pdf", "application/pdf",
                arArtPdf, "ART-AR-2026-9001", new DateTimeOffset(2028, 11, 30, 0, 0, 0, TimeSpan.Zero), $"Worker-{i}"));
            batch.Add(new DocumentPreVerificationRequest(
                Guid.NewGuid(), TenantId, "CL-DT-F30", $"f30-{i}.pdf", "application/pdf",
                clF30Pdf, "F30-CL-2026-11", new DateTimeOffset(2028, 12, 15, 0, 0, 0, TimeSpan.Zero), $"Worker-CL-{i}"));
        }

        for (var i = 0; i < 4; i++)
        {
            batch.Add(new DocumentPreVerificationRequest(
                Guid.NewGuid(), TenantId, "GEN-LIABILITY-INS", $"mismatch-{i}.pdf", "application/pdf",
                mismatchPdf, "POL-WRONG-0001", new DateTimeOffset(2028, 10, 20, 0, 0, 0, TimeSpan.Zero), $"Sub-{i}"));
        }

        // 5 additional distinct digital PDFs with unique policy numbers
        for (var i = 0; i < 5; i++)
        {
            var uniquePdf = BuildMultiPageCertificatePdf(
                policyNo: $"ART-UNIQ-2026-{100 + i}",
                taxId: "CUIT: 20-30123456-3",
                validUntil: "2028-09-30",
                extraHeader: "Cobertura ART y Responsabilidad Civil en Planta",
                pageCount: 4);
            batch.Add(new DocumentPreVerificationRequest(
                Guid.NewGuid(), TenantId, "AR-ART-NOREP", $"uniq-{i}.pdf", "application/pdf",
                uniquePdf, $"ART-UNIQ-2026-{100 + i}", new DateTimeOffset(2028, 9, 30, 0, 0, 0, TimeSpan.Zero), $"Crew-{i}"));
        }

        // 3 scanned JPEGs (2 distinct + 1 duplicate shared photo)
        var scannedJpeg2 = (byte[])scannedJpeg.Clone();
        scannedJpeg2[10] = 0x42;
        batch.Add(new DocumentPreVerificationRequest(
            Guid.NewGuid(), TenantId, "WORK-AT-HEIGHT-INS", "scan1.jpg", "image/jpeg",
            scannedJpeg, "POL-SCAN-500", new DateTimeOffset(2028, 8, 15, 0, 0, 0, TimeSpan.Zero), "Scan-1"));
        batch.Add(new DocumentPreVerificationRequest(
            Guid.NewGuid(), TenantId, "WORK-AT-HEIGHT-INS", "scan1-dup.jpg", "image/jpeg",
            scannedJpeg, "POL-SCAN-500", new DateTimeOffset(2028, 8, 15, 0, 0, 0, TimeSpan.Zero), "Scan-1-Dup"));
        batch.Add(new DocumentPreVerificationRequest(
            Guid.NewGuid(), TenantId, "WORK-AT-HEIGHT-INS", "scan2.jpg", "image/jpeg",
            scannedJpeg2, "POL-SCAN-500", new DateTimeOffset(2028, 8, 15, 0, 0, 0, TimeSpan.Zero), "Scan-2"));

        Assert.That(batch, Has.Count.EqualTo(20));

        // 1. Run UNOPTIMIZED baseline (legacy behavior: no Tier-0 short-circuit, no SHA-256 cache, raw binary PDF inline_data on Gemini)
        var legacyOptions = new AiPreVerificationOptions
        {
            EnableLocalTierZeroShortCircuit = false,
            EnableSha256ContentCache = false,
            MaxExtractedTextChars = 16384,
            TextFirstPdfMinChars = 999_999
        };
        var (legacyVerifier, legacyMeter) = await CreateMeteredGeminiVerifierAsync(legacyOptions);
        var legacyResults = new List<DocumentPreVerificationResult>();
        foreach (var req in batch)
        {
            legacyResults.Add(await legacyVerifier.AnalyzeAsync(req));
        }

        // 2. Run OPTIMIZED pipeline (default production options)
        var optOptions = new AiPreVerificationOptions();
        var (optVerifier, optMeter) = await CreateMeteredGeminiVerifierAsync(optOptions);
        var optResults = new List<DocumentPreVerificationResult>();
        foreach (var req in batch)
        {
            optResults.Add(await optVerifier.AnalyzeAsync(req));
        }

        // Verify 100% parity on mismatch detection and policy extraction
        for (var i = 0; i < batch.Count; i++)
        {
            Assert.That(optResults[i].Mismatches.Count, Is.EqualTo(legacyResults[i].Mismatches.Count), $"Mismatch parity failed at index {i}");
            Assert.That(optResults[i].ExtractedPolicyNumber, Is.EqualTo(legacyResults[i].ExtractedPolicyNumber), $"Policy parity failed at index {i}");
        }

        // Verify multi-page mismatch PDF sent to Gemini used compact text instead of inline_data binary base64
        Assert.That(optMeter.InlineBinaryPdfCount, Is.EqualTo(0));
        Assert.That(legacyMeter.InlineBinaryPdfCount, Is.GreaterThanOrEqualTo(17));

        var reductionRatio = 1.0 - ((double)optMeter.TotalBilledTokens / legacyMeter.TotalBilledTokens);
        TestContext.Out.WriteLine(
            $"20-Doc LATAM Batch => Legacy: {legacyMeter.HttpCalls} LLM calls / {legacyMeter.TotalBilledTokens:N0} tokens | "
            + $"Optimized: {optMeter.HttpCalls} LLM calls / {optMeter.TotalBilledTokens:N0} tokens | "
            + $"Net Reduction: {reductionRatio:P1}");

        // Must beat the >= 30% target decisively (expect > 70% reduction!)
        Assert.That(reductionRatio, Is.GreaterThanOrEqualTo(0.65), $"Expected >= 65% token reduction, got {reductionRatio:P1}");
        Assert.That(optMeter.HttpCalls, Is.EqualTo(3)); // 1 mismatch PDF (3 cached) + 2 unique JPEGs (1 cached), 13 clean PDFs Tier-0 local!

        var usageView = optVerifier.TokenOptimizer.GetMonthlyUsage(TenantId, configuredMonthlyBudget: 100_000);
        Assert.That(usageView.TierZeroShortCircuits, Is.EqualTo(13));
        Assert.That(usageView.Sha256CacheHits, Is.EqualTo(4));
        Assert.That(usageView.ExternalLlmCalls, Is.EqualTo(3));
        Assert.That(usageView.TokenReductionRatio, Is.GreaterThanOrEqualTo(0.60));
    }

    [Test]
    public void PdfTextExtractor_ExtractCompactForLlm_CompressesBoilerplateAndPreservesBuriedClauses()
    {
        var sb = new StringBuilder();
        for (var page = 1; page <= 6; page++)
        {
            sb.AppendLine(" ASEGURADORA DEL SUR S.A. — CONDICIONES GENERALES DE COBERTURA INDUSTRIAL ");
            sb.AppendLine($"Poliza: ART-2026-7744   CUIT: 20-30123456-3");
            for (var line = 0; line < 25; line++)
            {
                sb.AppendLine($"Articulo {page}.{line}: Texto contractual extenso de relleno legal sin datos variables relevantes para auditoria.");
            }
        }

        sb.AppendLine("ANEXO ESPECIAL: Se deja constancia de Cláusula de No Repetición a favor del comitente. Vigencia hasta: 2028-12-31.");
        var rawBytes = Encoding.UTF8.GetBytes(sb.ToString());

        var compact = PdfTextExtractor.ExtractCompactForLlm(rawBytes, "text/plain", maxChars: 2400);
        Assert.That(compact.Length, Is.LessThanOrEqualTo(2400));
        Assert.That(compact.Length, Is.LessThan(rawBytes.Length / 3));
        Assert.That(compact, Does.Contain("ART-2026-7744"));
        Assert.That(compact, Does.Contain("Cláusula de No Repetición"));
        Assert.That(compact, Does.Contain("2028-12-31"));
    }

    [Test]
    public async Task MonthlyTokenBudget_EnforcesCircuitBreakerAndExposesUsageRestEndpoint()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:MongoDb"] = "",
            ["BlobStorage:ServiceUrl"] = "",
            ["Auth:Jwt:SigningKey"] = "token-budget-integration-test-jwt-key-at-least-32-bytes!",
            ["ExpiryAlerts:Enabled"] = "false",
            ["AiPreVerification:AllowPrivateNetworkEndpoints"] = "true",
            ["AiPreVerification:AllowInsecureHttpEndpoints"] = "true"
        });

        // Start a local stub OpenAI endpoint that reports usage: prompt_tokens=420, completion_tokens=80 (500 total)
        var llmBuilder = WebApplication.CreateBuilder();
        llmBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var llmServer = llmBuilder.Build();
        var llmHits = 0;
        llmServer.MapPost("/v1/chat/completions", () =>
        {
            Interlocked.Increment(ref llmHits);
            return Results.Ok(new
            {
                choices = new[]
                {
                    new
                    {
                        message = new
                        {
                            content = JsonSerializer.Serialize(new
                            {
                                policyNumber = "POL-BUDGET-1",
                                taxId = "20-30123456-3",
                                expiresAtUtc = "2028-10-01",
                                keywords = new[] { "art" },
                                confidenceScore = 0.92,
                                summary = "Verified via metered mock."
                            })
                        }
                    }
                },
                usage = new { prompt_tokens = 420, completion_tokens = 80 }
            });
        });
        await llmServer.StartAsync();

        var (bus, _, _, _) = builder.AddDocumentaServices();
        await using var app = builder.Build();
        app.Services.GetRequiredService<DocumentCommandHandlers>().RegisterOn(bus);
        app.Services.GetRequiredService<GatePassReadModelProjector>().RegisterOn(bus);
        app.Services.GetRequiredService<GatePassCommandHandlers>().RegisterOn(bus);
        app.Services.GetRequiredService<GateCheckCommandHandlers>().RegisterOn(bus);

        app.UseAuthentication();
        app.UseAuthorization();
        var apiV1 = app.MapGroup("/api/v1");
        apiV1.MapApiV1AuthAndEvidence(ServiceCollectionExtensions.ApiAuthSchemes);
        apiV1.MapByoaiApiV1(ServiceCollectionExtensions.ApiAuthSchemes);
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        var loginResp = await client.PostAsJsonAsync("/api/v1/auth/token", new TokenLoginRequest("alice", "documenta"));
        using var loginDoc = JsonDocument.Parse(await loginResp.Content.ReadAsStringAsync());
        var jwt = loginDoc.RootElement.GetProperty("accessToken").GetString()!;

        // Configure tenant AI with MonthlyTokenBudget = 500
        using var putReq = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/tenants/{TenantId}/ai/config")
        {
            Content = JsonContent.Create(new UpdateTenantAiConfigRequest(
                AiProviderKind.OpenAiCompatible,
                llmServer.Urls.First(),
                "gpt-4o-mini",
                "sk-test-budget-key",
                AllowVision: true,
                MonthlyTokenBudget: 500))
        };
        putReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        var putResp = await client.SendAsync(putReq);
        Assert.That(putResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var verifier = app.Services.GetRequiredService<PluggableDocumentPreVerifier>();

        // 1st image call consumes 500 tokens -> hits budget ceiling
        var img1 = new DocumentPreVerificationRequest(
            Guid.NewGuid(), TenantId, "WORK-AT-HEIGHT-INS", "img1.jpg", "image/jpeg", [0xFF, 0xD8, 0x01], null, null, "W1");
        var res1 = await verifier.AnalyzeAsync(img1);
        Assert.That(res1.Provider, Is.EqualTo("openai-compatible:gpt-4o-mini"));
        Assert.That(res1.PromptTokens, Is.EqualTo(420));
        Assert.That(res1.CompletionTokens, Is.EqualTo(80));
        Assert.That(llmHits, Is.EqualTo(1));

        // 2nd distinct image call sees budget exceeded -> degrades to local Tier-0 with 0 external LLM hits!
        var img2 = new DocumentPreVerificationRequest(
            Guid.NewGuid(), TenantId, "WORK-AT-HEIGHT-INS", "img2.jpg", "image/jpeg", [0xFF, 0xD8, 0x02], null, null, "W2");
        var res2 = await verifier.AnalyzeAsync(img2);
        Assert.That(res2.OptimizationApplied, Is.EqualTo("budget-fallback"));
        Assert.That(res2.PromptTokens, Is.EqualTo(0));
        Assert.That(llmHits, Is.EqualTo(1));

        // Verify GET /api/v1/tenants/acme-plant/ai/usage
        using var usageReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/ai/usage");
        usageReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        var usageResp = await client.SendAsync(usageReq);
        Assert.That(usageResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var usage = await usageResp.Content.ReadFromJsonAsync<TenantAiTokenUsageView>();
        Assert.That(usage, Is.Not.Null);
        Assert.That(usage!.TotalTokensConsumed, Is.EqualTo(500));
        Assert.That(usage.MonthlyTokenBudget, Is.EqualTo(500));
        Assert.That(usage.IsBudgetExceeded, Is.True);
        Assert.That(usage.BudgetFallbacks, Is.EqualTo(1));
    }

    private static byte[] BuildMultiPageCertificatePdf(
        string policyNo,
        string taxId,
        string validUntil,
        string extraHeader,
        int pageCount)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);

        for (var p = 1; p <= pageCount; p++)
        {
            var page = builder.AddPage(PageSize.A4);
            var y = 780;
            page.AddText($"CERTIFICADO DE COBERTURA Y CUMPLIMIENTO INDUSTRIAL - PAGINA {p}/{pageCount}", 11, new PdfPoint(40, y), font);
            y -= 24;
            if (p == 1)
            {
                page.AddText(extraHeader, 11, new PdfPoint(40, y), font);
                y -= 20;
                page.AddText($"Policy / Poliza No: {policyNo}", 11, new PdfPoint(40, y), font);
                y -= 20;
                page.AddText(taxId, 11, new PdfPoint(40, y), font);
                y -= 20;
                page.AddText($"Valid Until / Vigencia hasta: {validUntil}", 11, new PdfPoint(40, y), font);
                y -= 24;
            }

            for (var line = 1; line <= 18; line++)
            {
                page.AddText(
                    $"Clausula general {p}.{line}: Condiciones reglamentarias estandar de seguridad e higiene industrial en planta.",
                    9,
                    new PdfPoint(40, y),
                    font);
                y -= 16;
            }
        }

        return builder.Build();
    }

    private sealed class TokenMeteringGeminiHandler : HttpMessageHandler
    {
        public int HttpCalls { get; private set; }
        public int InlineBinaryPdfCount { get; private set; }
        public long TotalBilledTokens { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpCalls++;
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);

            // Realistic multimodal vs compact-text token metering:
            // Raw binary PDF inline_data (~5 pages) bills ~1,650 tokens (330 tokens/page);
            // JPEG vision bills ~850 tokens; compact text bills actual char_length / 4!
            int promptTokens;
            if (body.Contains("\"mime_type\":\"application/pdf\"", StringComparison.Ordinal))
            {
                InlineBinaryPdfCount++;
                promptTokens = 1650;
            }
            else if (body.Contains("\"mime_type\":\"image/", StringComparison.Ordinal))
            {
                promptTokens = 850;
            }
            else
            {
                promptTokens = Math.Max(120, body.Length / 4);
            }

            const int completionTokens = 65;
            TotalBilledTokens += promptTokens + completionTokens;

            // Echo deterministic extracted values matching the document type so parity can be verified
            var (policy, expiry) = ResolveExpectedExtractionFromPayload(body);
            var llmPayload = JsonSerializer.Serialize(new
            {
                policyNumber = policy,
                taxId = body.Contains("12.344.678-K", StringComparison.OrdinalIgnoreCase) ? "12.344.678-K" : "20-30123456-3",
                expiresAtUtc = expiry,
                keywords = new[] { "art", "certificate" },
                confidenceScore = 0.93,
                summary = "Extracted by metered Gemini mock."
            });

            var geminiEnvelope = JsonSerializer.Serialize(new
            {
                candidates = new[]
                {
                    new { content = new { parts = new[] { new { text = llmPayload } } } }
                },
                usageMetadata = new
                {
                    promptTokenCount = promptTokens,
                    candidatesTokenCount = completionTokens
                }
            });

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(geminiEnvelope, Encoding.UTF8, "application/json")
            };
        }

        private static (string Policy, string Expiry) ResolveExpectedExtractionFromPayload(string body)
        {
            if (body.Contains("mime_type\":\"image/", StringComparison.Ordinal))
            {
                return ("POL-SCAN-500", "2028-08-15");
            }

            if (body.Contains("POL-ACTUAL-8888", StringComparison.Ordinal) || body.Contains("mismatch-", StringComparison.Ordinal))
            {
                return ("POL-ACTUAL-8888", "2028-10-20");
            }

            // If binary inline_data PDF was sent, decode base64 to extract the embedded policy string via PdfTextExtractor
            using var doc = JsonDocument.Parse(body);
            var parts = doc.RootElement.GetProperty("contents")[0].GetProperty("parts");
            if (parts.GetArrayLength() > 1 && parts[1].TryGetProperty("inline_data", out var inlineEl))
            {
                var pdfBytes = Convert.FromBase64String(inlineEl.GetProperty("data").GetString()!);
                var text = PdfTextExtractor.ExtractText(pdfBytes, "application/pdf");
                var local = new LocalHeuristicPreVerifier().AnalyzeAsync(new DocumentPreVerificationRequest(
                    Guid.Empty, TenantId, "RULE", "f.pdf", "text/plain", Encoding.UTF8.GetBytes(text), null, null, null)).GetAwaiter().GetResult();
                return (local.ExtractedPolicyNumber ?? "POL-UNKNOWN", local.ExtractedExpiresAtUtc?.ToString("yyyy-MM-dd") ?? "2028-12-31");
            }

            var textPart = parts[0].GetProperty("text").GetString() ?? string.Empty;
            var docBodyIdx = textPart.IndexOf("\nFile:", StringComparison.Ordinal);
            var cleanBody = docBodyIdx >= 0
                ? textPart[(textPart.IndexOf('\n', docBodyIdx + 1) + 1)..]
                : textPart;
            var textLocal = new LocalHeuristicPreVerifier().AnalyzeAsync(new DocumentPreVerificationRequest(
                Guid.Empty, TenantId, "RULE", "f.txt", "text/plain", Encoding.UTF8.GetBytes(cleanBody), null, null, null)).GetAwaiter().GetResult();
            return (textLocal.ExtractedPolicyNumber ?? "POL-UNKNOWN", textLocal.ExtractedExpiresAtUtc?.ToString("yyyy-MM-dd") ?? "2028-12-31");
        }
    }

    private sealed class MeteredHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static async Task<(PluggableDocumentPreVerifier Verifier, TokenMeteringGeminiHandler Meter)> CreateMeteredGeminiVerifierAsync(
        AiPreVerificationOptions options)
    {
        var store = new InMemoryTenantAiConfigStore();
        var protector = new AiSecretProtector("token-benchmark-master-key-at-least-32b!"u8.ToArray());
        var configService = new TenantAiConfigService(store, options, protector);
        await configService.SaveTenantConfigAsync(
            TenantId,
            new UpdateTenantAiConfigRequest(AiProviderKind.Gemini, null, "gemini-2.5-flash", "AIza-benchmark-key"),
            HostAdmin);

        var meter = new TokenMeteringGeminiHandler();
        var verifier = new PluggableDocumentPreVerifier(
            options,
            configService,
            new LocalHeuristicPreVerifier(),
            new MeteredHttpClientFactory(meter),
            NullLogger<PluggableDocumentPreVerifier>.Instance,
            new AiTokenOptimizer());

        return (verifier, meter);
    }
}
