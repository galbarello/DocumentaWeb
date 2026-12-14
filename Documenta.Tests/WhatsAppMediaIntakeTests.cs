using System.Net;
using System.Text;
using Documenta.Domain.GatePass;
using Documenta.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class WhatsAppMediaIntakeTests
{
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4 sample");
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private sealed class RouteHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static WhatsAppMediaDownloader Downloader(RouteHandler h, long max = 1024) =>
        new(new HttpClient(h), "tok", max);

    [Test]
    public void MediaSniffer_DetectsRealTypeByMagicBytes()
    {
        Assert.That(MediaSniffer.Detect(Pdf), Is.EqualTo("application/pdf"));
        Assert.That(MediaSniffer.Detect(Png), Is.EqualTo("image/png"));
        Assert.That(MediaSniffer.Detect([0xFF, 0xD8, 0xFF, 0xE0]), Is.EqualTo("image/jpeg"));
        Assert.That(MediaSniffer.Detect(Encoding.ASCII.GetBytes("RIFFxxxxWEBPVP8 ")), Is.EqualTo("image/webp"));
        Assert.That(MediaSniffer.Detect(Encoding.ASCII.GetBytes("MZ\u0090 exe")), Is.Null);
        Assert.That(MediaSniffer.Detect([]), Is.Null);
        Assert.That(MediaSniffer.Extension("image/webp"), Is.EqualTo(".webp"));
        Assert.That(MediaSniffer.Extension("x/y"), Is.EqualTo(".bin"));
    }

    [Test]
    public async Task Downloader_AcceptsAllowListedHostAndRejectsUnsafeInputs()
    {
        string meta = "{\"url\":\"https://lookaside.fbsbx.com/m/1\",\"file_size\":100}";
        var ok = new RouteHandler(r => r.RequestUri!.Host == "graph.facebook.com"
            ? Json(meta)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Pdf) });
        var res = await Downloader(ok).FetchAsync("12345");
        Assert.That(res.Success, Is.True);
        Assert.That(res.ContentType, Is.EqualTo("application/pdf"));

        Assert.That((await Downloader(ok).FetchAsync("../etc/passwd")).RejectCode, Is.EqualTo("invalid-media-id"));

        var evil = new RouteHandler(_ => Json("{\"url\":\"https://evil.example.com/x\"}"));
        Assert.That((await Downloader(evil).FetchAsync("1")).RejectCode, Is.EqualTo("host-not-allowed"));
        Assert.That(evil.Requests, Has.Count.EqualTo(1), "must not call a non-allow-listed host");

        var http = new RouteHandler(_ => Json("{\"url\":\"http://x.fbcdn.net/x\"}"));
        Assert.That((await Downloader(http).FetchAsync("1")).RejectCode, Is.EqualTo("host-not-allowed"));

        var bigDeclared = new RouteHandler(_ => Json("{\"url\":\"https://x.fbcdn.net/x\",\"file_size\":999999}"));
        Assert.That((await Downloader(bigDeclared).FetchAsync("1")).RejectCode, Is.EqualTo("too-large"));

        var bigActual = new RouteHandler(r => r.RequestUri!.Host == "graph.facebook.com"
            ? Json("{\"url\":\"https://x.fbcdn.net/x\"}")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[5000]) });
        Assert.That((await Downloader(bigActual).FetchAsync("1")).RejectCode, Is.EqualTo("too-large"));

        var exe = new RouteHandler(r => r.RequestUri!.Host == "graph.facebook.com"
            ? Json("{\"url\":\"https://x.fbcdn.net/x\"}")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes("MZ-not-a-pdf")) });
        Assert.That((await Downloader(exe).FetchAsync("1")).RejectCode, Is.EqualTo("unsupported-type"));

        var metaFail = new RouteHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        Assert.That((await Downloader(metaFail).FetchAsync("1")).RejectCode, Is.EqualTo("meta-lookup-failed"));

        var redirect = new RouteHandler(r => r.RequestUri!.Host == "graph.facebook.com"
            ? Json("{\"url\":\"https://x.fbcdn.net/x\"}")
            : new HttpResponseMessage(HttpStatusCode.Redirect));
        Assert.That((await Downloader(redirect).FetchAsync("1")).RejectCode, Is.EqualTo("download-failed"));

        var badJson = new RouteHandler(_ => Json("not json"));
        Assert.That((await Downloader(badJson).FetchAsync("1")).RejectCode, Is.EqualTo("download-error"));

        Assert.That((await new UnavailableMediaSource().FetchAsync("1")).RejectCode, Is.EqualTo("media-not-configured"));
        Assert.That(await new NoOpMalwareScanner().IsCleanAsync(Pdf), Is.True);
    }

    [Test]
    public async Task DedupeRateLimiterAndQueue_BehaveAsSpecified()
    {
        var dedupe = new InMemoryWhatsAppMessageDeduper();
        Assert.That(await dedupe.TryMarkFirstSeenAsync("m1"), Is.True);
        Assert.That(await dedupe.TryMarkFirstSeenAsync("m1"), Is.False);

        var limiter = new WhatsAppRateLimiter(2, TimeSpan.FromMinutes(10));
        var t0 = DateTimeOffset.UtcNow;
        Assert.That(limiter.TryAcquire("p", t0), Is.True);
        Assert.That(limiter.TryAcquire("p", t0), Is.True);
        Assert.That(limiter.TryAcquire("p", t0), Is.False);
        Assert.That(limiter.TryAcquire("other", t0), Is.True);
        Assert.That(limiter.TryAcquire("p", t0.AddMinutes(11)), Is.True);

        var queue = new WhatsAppIngestQueue(1);
        Assert.That(queue.TryEnqueue(new InboundWhatsAppMessage("a", "1", "text", "hi")), Is.True);
        Assert.That(queue.TryEnqueue(new InboundWhatsAppMessage("b", "1", "text", "hi")), Is.False);
    }

    [Test]
    public async Task Directory_SupportsWorkerLinksAndRevocationScopedToOrg()
    {
        var dir = new WhatsAppContactDirectory(new InMemoryWhatsAppContactStore());
        await dir.LinkAsync("+54 9 11 1", "t1", "org1", "en", " w-7 ");
        var link = await dir.FindActiveAsync("5491 1 1");
        Assert.That(link!.WorkerId, Is.EqualTo("w-7"));
        Assert.That(link.Locale, Is.EqualTo("en"));

        Assert.That(await dir.RevokeAsync("5491 1 1", "t1", "other-org"), Is.False);
        Assert.That(await dir.RevokeAsync("000", "t1", "org1"), Is.False);
        Assert.That(await dir.RevokeAsync("5491 1 1", "t1", "org1"), Is.True);
        Assert.That(await dir.FindActiveAsync("5491 1 1"), Is.Null);
        Assert.That((await dir.FindAsync("5491 1 1"))!.Revoked, Is.True);
    }

    [Test]
    public void ParseMessages_ExtractsIdsAndMediaFields()
    {
        const string json = """
            {"entry":[{"changes":[{"value":{"messages":[
              {"from":"549","id":"wamid.1","type":"document","document":{"id":"777","mime_type":"application/pdf","filename":"f931.pdf","caption":"F931"}},
              {"from":"549","id":"wamid.2","type":"text","text":{"body":"hola"}},
              {"id":"no-from","type":"text"}
            ]}}]}]}
            """;
        var msgs = LatamL2Endpoints.ParseMessages(Encoding.UTF8.GetBytes(json));
        Assert.That(msgs, Has.Count.EqualTo(2));
        Assert.That(msgs[0].IsMedia, Is.True);
        Assert.That(msgs[0].MediaId, Is.EqualTo("777"));
        Assert.That(msgs[0].FileName, Is.EqualTo("f931.pdf"));
        Assert.That(msgs[1].Text, Is.EqualTo("hola"));
        Assert.That(LatamL2Endpoints.ParseMessages(Encoding.UTF8.GetBytes("{bad")), Is.Empty);
        Assert.That(LatamL2Endpoints.ParseMessages(Encoding.UTF8.GetBytes("{}")), Is.Empty);
    }

    private sealed class FakeMedia(MediaFetchResult result) : IWhatsAppMediaSource
    {
        public int Calls { get; private set; }

        public Task<MediaFetchResult> FetchAsync(string mediaId, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(result);
        }
    }

    private sealed class RecordingSender : IWhatsAppSender
    {
        public List<string> Texts { get; } = [];

        public Task SendTextAsync(string toPhone, string text, CancellationToken ct = default)
        {
            Texts.Add(text);
            return Task.CompletedTask;
        }
    }

    private sealed class DirtyScanner : IMalwareScanner
    {
        public Task<bool> IsCleanAsync(byte[] content, CancellationToken ct = default) => Task.FromResult(false);
    }

    private static async Task<(WhatsAppIngestService Svc, RecordingSender Sender, FakeMedia Media)> BuildAsync(
        MediaFetchResult media, IMalwareScanner? scanner = null, int limit = 10)
    {
        var dir = new WhatsAppContactDirectory(new InMemoryWhatsAppContactStore());
        await dir.LinkAsync("5491100000001", "acme-plant", "apex-contractors", "es");
        var fake = new FakeMedia(media);
        var sender = new RecordingSender();
        var svc = new WhatsAppIngestService(
            dir,
            new PaymentClearanceEvaluator(new InMemoryGatePassReadStore()),
            fake,
            scanner ?? new NoOpMalwareScanner(),
            new InMemoryWhatsAppMessageDeduper(),
            new WhatsAppRateLimiter(limit),
            sender,
            new ConfigurationBuilder().Build());
        return (svc, sender, fake);
    }

    private static InboundWhatsAppMessage Media(string id) =>
        new(id, "5491100000001", "document", null, "999", "application/pdf", "x.pdf");

    [Test]
    public async Task IngestService_AcceptsRejectsDedupesAndRateLimitsMedia()
    {
        var (svc, sender, media) = await BuildAsync(MediaFetchResult.Ok(Pdf, "application/pdf"), limit: 2);
        await svc.HandleAsync(Media("a"));
        await svc.HandleAsync(Media("a")); // duplicate -> silent
        Assert.That(sender.Texts, Has.Count.EqualTo(1));
        Assert.That(sender.Texts[0], Does.Contain("Documento recibido"));
        Assert.That(media.Calls, Is.EqualTo(1));

        await svc.HandleAsync(Media("b"));
        await svc.HandleAsync(Media("c"));
        Assert.That(sender.Texts[^1], Does.Contain("Demasiados archivos"));

        var (svc2, sender2, _) = await BuildAsync(MediaFetchResult.Reject("too-large"));
        await svc2.HandleAsync(Media("d"));
        Assert.That(sender2.Texts[0], Does.Contain("muy grande"));

        var (svc3, sender3, _) = await BuildAsync(MediaFetchResult.Ok(Pdf, "application/pdf"), new DirtyScanner());
        await svc3.HandleAsync(Media("e"));
        Assert.That(sender3.Texts[0], Does.Contain("bloqueado"));

        await svc3.HandleAsync(new InboundWhatsAppMessage("f", "5491100000001", "text", "hola"));
        Assert.That(sender3.Texts[^1], Does.Contain("Documenta GatePass"));
        await svc3.HandleAsync(new InboundWhatsAppMessage("g", "5491100000001", "text", "qr"));
        Assert.That(sender3.Texts[^1], Does.Contain("GatePass"));
        await svc3.HandleAsync(new InboundWhatsAppMessage("h", "5499999999999", "image", null, "1"));
        Assert.That(sender3.Texts[^1], Does.Contain("no está vinculado"));
    }

    [Test]
    public void ConciergeTexts_CoverAllLocalesAndCodes()
    {
        foreach (var loc in new[] { "es", "pt", "en" })
        {
            Assert.That(WhatsAppConcierge.RateLimitedText(loc), Is.Not.Empty);
            foreach (var code in new[] { "too-large", "unsupported-type", "malware", "download-error" })
            {
                Assert.That(WhatsAppConcierge.MediaRejectedText(loc, code), Is.Not.Empty);
            }
        }

        Assert.That(NullLogger<WhatsAppIngestWorker>.Instance, Is.Not.Null);
    }
}
