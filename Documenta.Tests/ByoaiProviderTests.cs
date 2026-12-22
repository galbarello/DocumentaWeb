using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bunit;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Web.Ai;
using Documenta.Web.Auth;
using Documenta.Web.Components.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using NUnit.Framework;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Documenta.Tests;

[TestFixture]
public class ByoaiProviderTests
{
    private const string TenantId = "acme-plant";
    private static readonly byte[] TestMasterKey = "unit-test-byoai-master-key-32-bytes!"u8.ToArray();

    private static readonly TenantActorContext HostAdmin = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static readonly TenantActorContext ContractorAdmin = new(
        "contractor1", "Elena Rojas", null, "apex-contractors", null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.ContractorAdmin });

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string? Body)> Captured { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : null;
            Captured.Add((request, body));
            return responder(request, body);
        }
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [Test]
    public void AiSecretProtector_EncryptsWithUniqueNoncesDecryptsAndRejectsTampering()
    {
        var protector = new AiSecretProtector(TestMasterKey);

        var (enc1, hint1) = protector.Protect("sk-live-secret-key-9876");
        var (enc2, _) = protector.Protect("sk-live-secret-key-9876");

        Assert.That(enc1, Is.Not.Null.And.StartsWith("v1:"));
        Assert.That(enc1, Is.Not.EqualTo(enc2)); // unique random 96-bit nonce per encryption
        Assert.That(enc1, Does.Not.Contain("sk-live-secret-key-9876"));
        Assert.That(hint1, Is.EqualTo("sk-…9876"));
        Assert.That(protector.Unprotect(enc1), Is.EqualTo("sk-live-secret-key-9876"));
        Assert.That(protector.Unprotect(enc2), Is.EqualTo("sk-live-secret-key-9876"));

        // Tampering ciphertext invalidates GCM auth tag
        var tampered = enc1![..^2] + (enc1[^1] == 'A' ? "BB" : "AA");
        Assert.Throws<AuthenticationTagMismatchException>(() => protector.Unprotect(tampered));
    }

    [Test]
    public void AiEndpointSecurityGuard_BlocksMetadataSsrfEnforcesHttpsAndAirGapLock()
    {
        var defaultOpts = new AiPreVerificationOptions
        {
            LockToLocalOnly = false,
            AllowPrivateNetworkEndpoints = true,
            AllowInsecureHttpEndpoints = false
        };

        // Private Docker service allowed when AllowPrivateNetworkEndpoints=true
        Assert.DoesNotThrow(() => AiEndpointSecurityGuard.ValidateProviderAndEndpoint(
            AiProviderKind.Ollama, "http://ai-model:11434", defaultOpts));

        // Cloud metadata endpoints ALWAYS blocked
        var awsMeta = Assert.Throws<DomainError>(() => AiEndpointSecurityGuard.ValidateProviderAndEndpoint(
            AiProviderKind.OpenAiCompatible, "http://169.254.169.254/latest/meta-data", defaultOpts));
        Assert.That(awsMeta!.Name, Is.EqualTo("ssrf-blocked"));

        var gcpMeta = Assert.Throws<DomainError>(() => AiEndpointSecurityGuard.ValidateProviderAndEndpoint(
            AiProviderKind.OpenAiCompatible, "http://metadata.google.internal/computeMetadata/v1", defaultOpts));
        Assert.That(gcpMeta!.Name, Is.EqualTo("ssrf-blocked"));

        // External HTTP without HTTPS blocked
        var insecure = Assert.Throws<DomainError>(() => AiEndpointSecurityGuard.ValidateProviderAndEndpoint(
            AiProviderKind.OpenAiCompatible, "http://api.openai.com", defaultOpts));
        Assert.That(insecure!.Name, Is.EqualTo("insecure-ai-endpoint"));

        // SaaS mode blocks private/loopback endpoints
        var saasOpts = new AiPreVerificationOptions { AllowPrivateNetworkEndpoints = false };
        var privateErr = Assert.Throws<DomainError>(() => AiEndpointSecurityGuard.ValidateProviderAndEndpoint(
            AiProviderKind.Ollama, "http://127.0.0.1:11434", saasOpts));
        Assert.That(privateErr!.Name, Is.EqualTo("ssrf-blocked"));

        // Air-gap lock blocks cloud providers while allowing Local & Ollama
        var airGapOpts = new AiPreVerificationOptions { LockToLocalOnly = true, AllowPrivateNetworkEndpoints = true };
        Assert.DoesNotThrow(() => AiEndpointSecurityGuard.ValidateProviderAndEndpoint(
            AiProviderKind.Ollama, "http://ai-model:11434", airGapOpts));
        var lockedErr = Assert.Throws<DomainError>(() => AiEndpointSecurityGuard.ValidateProviderAndEndpoint(
            AiProviderKind.Gemini, null, airGapOpts));
        Assert.That(lockedErr!.Name, Is.EqualTo("ai-airgap-locked"));
    }

    [Test]
    public async Task TenantAiConfigService_EncryptsKeyPreservesOnPartialUpdateAndResets()
    {
        var store = new InMemoryTenantAiConfigStore();
        var options = new AiPreVerificationOptions();
        var protector = new AiSecretProtector(TestMasterKey);
        var service = new TenantAiConfigService(store, options, protector);

        // Non-HostAdmin rejected
        var forbidden = Assert.ThrowsAsync<DomainError>(() => service.SaveTenantConfigAsync(
            TenantId,
            new UpdateTenantAiConfigRequest(AiProviderKind.Gemini, null, "gemini-2.5-flash", "AIzaSy-secret-key-4321"),
            ContractorAdmin));
        Assert.That(forbidden!.Name, Is.EqualTo("tenant-forbidden"));

        // Save with API key
        var view1 = await service.SaveTenantConfigAsync(
            TenantId,
            new UpdateTenantAiConfigRequest(AiProviderKind.Gemini, null, "gemini-2.5-flash", "AIzaSy-secret-key-4321"),
            HostAdmin);

        Assert.That(view1.Provider, Is.EqualTo(AiProviderKind.Gemini));
        Assert.That(view1.HasApiKey, Is.True);
        Assert.That(view1.ApiKeyHint, Is.EqualTo("AIz…4321"));
        Assert.That(view1.IsTenantOverride, Is.True);

        var rawStored = (await store.GetAsync(TenantId))!;
        Assert.That(rawStored.EncryptedApiKey, Does.Not.Contain("AIzaSy-secret-key-4321"));

        // Partial update with null ApiKey preserves existing encrypted key
        var view2 = await service.SaveTenantConfigAsync(
            TenantId,
            new UpdateTenantAiConfigRequest(AiProviderKind.Gemini, null, "gemini-2.5-pro", ApiKey: null, TimeoutSeconds: 45),
            HostAdmin);

        Assert.That(view2.Model, Is.EqualTo("gemini-2.5-pro"));
        Assert.That(view2.HasApiKey, Is.True);
        Assert.That(view2.TimeoutSeconds, Is.EqualTo(45));
        var eff = await service.ResolveEffectiveAsync(TenantId);
        Assert.That(eff.ApiKey, Is.EqualTo("AIzaSy-secret-key-4321"));

        // Reset restores platform default (Local)
        var reset = await service.ResetTenantConfigAsync(TenantId, HostAdmin);
        Assert.That(reset.Provider, Is.EqualTo(AiProviderKind.Local));
        Assert.That(reset.IsTenantOverride, Is.False);
    }

    [Test]
    public async Task PluggableDocumentPreVerifier_SupportsOllamaVision_OpenAiVision_Azure_Anthropic_AndFallback()
    {
        var store = new InMemoryTenantAiConfigStore();
        var options = new AiPreVerificationOptions();
        var protector = new AiSecretProtector(TestMasterKey);
        var configService = new TenantAiConfigService(store, options, protector);

        var extractedJson = JsonSerializer.Serialize(new
        {
            policyNumber = "POL-VISION-777",
            taxId = "30-71234567-9",
            expiresAtUtc = "2028-09-15",
            keywords = new[] { "work at height", "art" },
            confidenceScore = 0.93,
            summary = "Extracted from uploaded certificate."
        });

        var forceError = false;
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (forceError)
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("upstream error")
                };
            }

            var uri = req.RequestUri!.ToString();
            string responseBody;
            if (uri.Contains("/api/chat", StringComparison.Ordinal))
            {
                responseBody = JsonSerializer.Serialize(new { message = new { content = extractedJson } });
            }
            else if (uri.Contains("/v1/messages", StringComparison.Ordinal))
            {
                // Wrap in markdown code fence to verify defensive stripping
                responseBody = JsonSerializer.Serialize(new
                {
                    content = new[] { new { text = $"```json\n{extractedJson}\n```" } }
                });
            }
            else
            {
                responseBody = JsonSerializer.Serialize(new
                {
                    choices = new[] { new { message = new { content = extractedJson } } }
                });
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            };
        });

        var verifier = new PluggableDocumentPreVerifier(
            options,
            configService,
            new LocalHeuristicPreVerifier(),
            new StubHttpClientFactory(handler),
            NullLogger<PluggableDocumentPreVerifier>.Instance);

        var jpegReq = new DocumentPreVerificationRequest(
            Guid.NewGuid(), TenantId, "WORK-AT-HEIGHT-INS", "photo.jpg", "image/jpeg",
            [0xFF, 0xD8, 0xFF, 0xE0],
            SubmittedPolicyNumber: "POL-DECLARED-111",
            SubmittedExpiresAtUtc: new DateTimeOffset(2028, 9, 15, 0, 0, 0, TimeSpan.Zero),
            ExpectedSubjectLabel: "Juan Perez");

        // 1. Ollama local Docker vision model (native images + JSON schema format)
        await configService.SaveTenantConfigAsync(
            TenantId,
            new UpdateTenantAiConfigRequest(AiProviderKind.Ollama, "http://ai-model:11434", "documenta-ocr", null, AllowVision: true),
            HostAdmin);

        var ollamaRes = await verifier.AnalyzeAsync(jpegReq);
        Assert.That(ollamaRes.Provider, Is.EqualTo("ollama:documenta-ocr"));
        Assert.That(ollamaRes.ExtractedPolicyNumber, Is.EqualTo("POL-VISION-777"));
        Assert.That(ollamaRes.Mismatches, Has.Count.EqualTo(1)); // policy mismatch flagged deterministically
        Assert.That(handler.Captured[^1].Body, Does.Contain("\"images\""));
        Assert.That(handler.Captured[^1].Body, Does.Contain("\"format\""));

        // 2. OpenAiCompatible multimodal image_url
        await configService.SaveTenantConfigAsync(
            TenantId,
            new UpdateTenantAiConfigRequest(AiProviderKind.OpenAiCompatible, "https://api.openai.com", "gpt-4o-mini", "sk-openai-1234", AllowVision: true),
            HostAdmin);

        var oaiRes = await verifier.AnalyzeAsync(jpegReq);
        Assert.That(oaiRes.Provider, Is.EqualTo("openai-compatible:gpt-4o-mini"));
        Assert.That(handler.Captured[^1].Body, Does.Contain("data:image/jpeg;base64,"));

        // 3. AzureOpenAi deployment routing & api-key header
        await configService.SaveTenantConfigAsync(
            TenantId,
            new UpdateTenantAiConfigRequest(
                AiProviderKind.AzureOpenAi, "https://contoso.openai.azure.com", "gpt-4o-mini", "az-secret-9999",
                AzureDeployment: "gatepass-ocr", AzureApiVersion: "2024-10-21", AllowVision: true),
            HostAdmin);

        var azRes = await verifier.AnalyzeAsync(jpegReq);
        Assert.That(azRes.Provider, Is.EqualTo("azure-openai:gatepass-ocr"));
        Assert.That(handler.Captured[^1].Request.RequestUri!.ToString(), Does.Contain("/openai/deployments/gatepass-ocr/chat/completions?api-version=2024-10-21"));
        Assert.That(handler.Captured[^1].Request.Headers.GetValues("api-key").Single(), Is.EqualTo("az-secret-9999"));

        // 4. Anthropic native PDF document block + markdown code-fence stripping
        await configService.SaveTenantConfigAsync(
            TenantId,
            new UpdateTenantAiConfigRequest(AiProviderKind.Anthropic, null, "claude-3-5-haiku-latest", "sk-ant-key-8888"),
            HostAdmin);

        var pdfReq = jpegReq with
        {
            FileName = "cert.pdf",
            ContentType = "application/pdf",
            ContentBytes = Encoding.UTF8.GetBytes("%PDF-1.4\nPolicy No: POL-FALLBACK-55\nValid Until: 2028-09-15")
        };
        var antRes = await verifier.AnalyzeAsync(pdfReq);
        Assert.That(antRes.Provider, Is.EqualTo("anthropic:claude-3-5-haiku-latest"));
        Assert.That(antRes.ExtractedPolicyNumber, Is.EqualTo("POL-VISION-777"));
        Assert.That(handler.Captured[^1].Body, Does.Contain("\"type\":\"document\""));

        // 5. Connection test succeeds on healthy provider, reports explicit failure on HTTP 500
        var okTest = await verifier.TestConnectionAsync(TenantId);
        Assert.That(okTest.Success, Is.True);
        Assert.That(okTest.ExtractedPolicyNumber, Is.EqualTo("POL-VISION-777"));

        forceError = true;
        var failTest = await verifier.TestConnectionAsync(TenantId);
        Assert.That(failTest.Success, Is.False);
        Assert.That(failTest.ErrorMessage, Does.Contain("500"));

        // 6. Regular AnalyzeAsync degrades gracefully to heuristic-local on HTTP 500
        var fallbackRes = await verifier.AnalyzeAsync(pdfReq);
        Assert.That(fallbackRes.Provider, Is.EqualTo("heuristic-local"));
        Assert.That(fallbackRes.ExtractedPolicyNumber, Is.EqualTo("POL-FALLBACK-55"));
    }

    [Test]
    public void PdfTextExtractor_ExtractsTextFromRealBinaryPdfDocument()
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(PageSize.A4);
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        page.AddText("CERTIFICATE OF WORK AT HEIGHT INSURANCE", 14, new PdfPoint(40, 760), font);
        page.AddText("Policy Number: POL-PDFPIG-4400", 12, new PdfPoint(40, 730), font);
        page.AddText("CUIT: 30-71234567-9", 12, new PdfPoint(40, 710), font);
        page.AddText("Valid Until: 2028-11-30", 12, new PdfPoint(40, 690), font);
        var pdfBytes = builder.Build();

        var extracted = PdfTextExtractor.ExtractText(pdfBytes, "application/pdf");

        Assert.That(extracted, Does.Contain("POL-PDFPIG-4400"));
        Assert.That(extracted, Does.Contain("30-71234567-9"));
        Assert.That(extracted, Does.Contain("2028-11-30"));
    }

    [Test]
    public void HostAiSettingsPage_EnforcesHostAdminAndAppliesDockerModelPreset()
    {
        // ContractorAdmin blocked
        {
            using var ctx = new BunitContext();
            var store = new InMemoryTenantAiConfigStore();
            var opts = new AiPreVerificationOptions();
            var cfgSvc = new TenantAiConfigService(store, opts, new AiSecretProtector(TestMasterKey));
            var verifier = new PluggableDocumentPreVerifier(
                opts, cfgSvc, new LocalHeuristicPreVerifier(),
                new StubHttpClientFactory(new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK))),
                NullLogger<PluggableDocumentPreVerifier>.Instance);

            ctx.Services.AddSingleton(cfgSvc);
            ctx.Services.AddSingleton(verifier);
            ctx.Services.AddSingleton<Documenta.Web.Localization.IUiLocalizer, Documenta.Web.Localization.UiLocalizer>();
            ctx.Services.AddSingleton<ICurrentActorService>(new StaticCurrentActorService(
                new ActorContext("contractor1", "Elena", DocumentRole.Viewer), isAuthenticated: true, ContractorAdmin));

            var cut = ctx.Render<HostAiSettings>();
            Assert.That(cut.Markup, Does.Contain("Access denied"));
            Assert.That(cut.FindAll("#ai-save-btn"), Is.Empty);
        }

        // HostAdmin can load preset and save
        {
            using var ctx = new BunitContext();
            var store = new InMemoryTenantAiConfigStore();
            var opts = new AiPreVerificationOptions();
            var cfgSvc = new TenantAiConfigService(store, opts, new AiSecretProtector(TestMasterKey));
            var verifier = new PluggableDocumentPreVerifier(
                opts, cfgSvc, new LocalHeuristicPreVerifier(),
                new StubHttpClientFactory(new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK))),
                NullLogger<PluggableDocumentPreVerifier>.Instance);

            ctx.Services.AddSingleton(cfgSvc);
            ctx.Services.AddSingleton(verifier);
            ctx.Services.AddSingleton<Documenta.Web.Localization.IUiLocalizer, Documenta.Web.Localization.UiLocalizer>();
            ctx.Services.AddSingleton<ICurrentActorService>(new StaticCurrentActorService(
                new ActorContext("alice", "Alice Chen", DocumentRole.Editor), isAuthenticated: true, HostAdmin));

            var cut = ctx.Render<HostAiSettings>();
            cut.FindAll("button").First(b => b.TextContent.Contains("Preset: Local Docker Model")).Click();
            cut.Find("#ai-save-btn").Click();

            Assert.That(cut.Markup, Does.Contain("Saved BYOAI configuration"));
            Assert.That(cut.Markup, Does.Contain("documenta-ocr"));
            Assert.That(cut.Markup, Does.Contain("http://ai-model:11434"));
        }
    }

    [Test]
    [Explicit("Requires a running MongoDB instance at mongodb://localhost:27017")]
    [Category("Integration")]
    public async Task MongoTenantAiConfigStore_PersistsEncryptedConfigAndResetsInMongo()
    {
        var connectionString = Environment.GetEnvironmentVariable("DOCUMENTA_MONGODB_URI") ?? "mongodb://localhost:27017";
        var dbName = $"documenta_byoai_it_{Guid.NewGuid():N}";
        var client = new MongoClient(connectionString);
        var db = client.GetDatabase(dbName);

        try
        {
            var store = new MongoTenantAiConfigStore(db);
            await store.EnsureIndexesAsync();

            var protector = new AiSecretProtector(TestMasterKey);
            var service = new TenantAiConfigService(store, new AiPreVerificationOptions(), protector);

            var savedView = await service.SaveTenantConfigAsync(
                TenantId,
                new UpdateTenantAiConfigRequest(
                    AiProviderKind.Ollama, "http://ai-model:11434", "documenta-ocr", "optional-token-5678",
                    TimeoutSeconds: 45, AllowVision: true, CustomInstructions: "Spanish ART certificates"),
                HostAdmin);

            Assert.That(savedView.Provider, Is.EqualTo(AiProviderKind.Ollama));
            Assert.That(savedView.HasApiKey, Is.True);
            Assert.That(savedView.ApiKeyHint, Is.EqualTo("opt…5678"));

            var rawDoc = (await store.GetAsync(TenantId))!;
            Assert.That(rawDoc.EncryptedApiKey, Does.StartWith("v1:"));
            Assert.That(rawDoc.EncryptedApiKey, Does.Not.Contain("optional-token-5678"));

            var eff = await service.ResolveEffectiveAsync(TenantId);
            Assert.That(eff.ApiKey, Is.EqualTo("optional-token-5678"));

            var reset = await service.ResetTenantConfigAsync(TenantId, HostAdmin);
            Assert.That(reset.Provider, Is.EqualTo(AiProviderKind.Local));
            Assert.That(reset.IsTenantOverride, Is.False);
        }
        finally
        {
            await client.DropDatabaseAsync(dbName);
        }
    }
}
