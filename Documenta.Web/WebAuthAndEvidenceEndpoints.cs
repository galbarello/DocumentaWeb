using Documenta.Domain.ReadModels;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Documenta.Web;

internal static class WebAuthAndEvidenceEndpoints
{
    public static string SanitizeReturnUrl(string? returnUrl) =>
        !string.IsNullOrWhiteSpace(returnUrl)
        && returnUrl.StartsWith('/')
        && !returnUrl.StartsWith("//", StringComparison.Ordinal)
        && !returnUrl.StartsWith("/\\", StringComparison.Ordinal)
            ? returnUrl
            : "/";

    public static void UseBaselineSecurityHeaders(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.TryAdd("X-Content-Type-Options", "nosniff");
                context.Response.Headers.TryAdd("X-Frame-Options", "DENY");
                context.Response.Headers.TryAdd("Referrer-Policy", "no-referrer");
                context.Response.Headers.TryAdd("Permissions-Policy", "camera=(self), geolocation=(), microphone=()");
                return Task.CompletedTask;
            });
            await next().ConfigureAwait(false);
        });
    }

    public static void MapWebCookieAuthEndpoints(this WebApplication app)
    {
        app.MapPost("/auth/login", async (
            HttpContext httpContext,
            UserDirectory directory,
            [FromForm] string username,
            [FromForm] string password,
            [FromForm] string? returnUrl,
            CancellationToken ct) =>
        {
            var user = await directory.AuthenticateFullAsync(username, password, ct).ConfigureAwait(false);
            if (user is null)
            {
                return Results.Redirect($"/login?error=invalid&returnUrl={Uri.EscapeDataString(SanitizeReturnUrl(returnUrl))}");
            }

            await httpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                UserDirectory.CreatePrincipal(user)).ConfigureAwait(false);

            return Results.Redirect(SanitizeReturnUrl(returnUrl));
        });

        app.MapPost("/auth/demo-login", async (
            HttpContext httpContext,
            UserDirectory directory,
            [FromForm] string username,
            [FromForm] string? returnUrl) =>
        {
            var user = directory.FindDemoUser(username);
            if (user is null)
            {
                return Results.Redirect("/login?error=invalid");
            }

            await httpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                UserDirectory.CreatePrincipal(user)).ConfigureAwait(false);

            return Results.Redirect(SanitizeReturnUrl(returnUrl));
        });

        app.MapPost("/auth/logout", async (HttpContext httpContext) =>
        {
            await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme).ConfigureAwait(false);
            return Results.Redirect("/login");
        });
    }

    public static void MapApiV1AuthAndEvidence(this RouteGroupBuilder apiV1, string authSchemes)
    {
        var auth = new AuthorizeAttribute { AuthenticationSchemes = authSchemes };

        apiV1.MapPost("/auth/token", async (
            TokenLoginRequest request,
            UserDirectory directory,
            JwtTokenService tokenService,
            CancellationToken ct) =>
        {
            var user = await directory.AuthenticateFullAsync(request.Username, request.Password, ct).ConfigureAwait(false);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            var pair = await tokenService.IssueTokenPairAsync(user, cancellationToken: ct).ConfigureAwait(false);
            return Results.Ok(pair);
        }).DisableAntiforgery();

        apiV1.MapPost("/auth/refresh", async (
            RefreshTokenRequest request,
            JwtTokenService tokenService,
            CancellationToken ct) =>
        {
            var pair = await tokenService.RefreshAsync(request.RefreshToken, ct).ConfigureAwait(false);
            return pair is null ? Results.Unauthorized() : Results.Ok(pair);
        }).DisableAntiforgery();

        apiV1.MapPost("/auth/revoke", async (
            RefreshTokenRequest request,
            JwtTokenService tokenService,
            CancellationToken ct) =>
        {
            await tokenService.RevokeAsync(request.RefreshToken, ct).ConfigureAwait(false);
            return Results.NoContent();
        }).DisableAntiforgery();

        apiV1.MapGet("/auth/me", (HttpContext httpContext) =>
        {
            var tenantActor = httpContext.User.ToTenantActorContext();
            return Results.Ok(new
            {
                tenantActor.ActorId,
                tenantActor.DisplayName,
                tenantActor.TenantId,
                tenantActor.ContractorOrgId,
                tenantActor.AssignedSiteId,
                tenantActor.AuthorizedTenantIds,
                Roles = tenantActor.Roles.Select(r => r.ToString()).ToList()
            });
        }).RequireAuthorization(auth);

        apiV1.MapPost("/tenants/{tenantId}/evidence", (
            string tenantId,
            HttpContext httpContext,
            IBlobStorage blobStorage,
            IMalwareScanner malwareScanner,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = httpContext.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            if (!actor.IsPlatformAdmin
                && !actor.HasRole(GatePassRole.HostAdmin)
                && !actor.HasRole(GatePassRole.ContractorAdmin)
                && !actor.HasRole(GatePassRole.ContractorWorker))
            {
                throw DomainError.Named("tenant-forbidden", "Insufficient role to upload compliance evidence.");
            }

            if (!httpContext.Request.HasFormContentType)
            {
                return Results.BadRequest(new { Error = "Multipart form-data with a 'file' field is required." });
            }

            var form = await httpContext.Request.ReadFormAsync(ct).ConfigureAwait(false);
            var file = form.Files.GetFile("file") ?? (form.Files.Count > 0 ? form.Files[0] : null);
            if (file is null)
            {
                return Results.BadRequest(new { Error = "Missing 'file' upload." });
            }

            using var buffer = new MemoryStream();
            await using (var uploadStream = file.OpenReadStream())
            {
                await uploadStream.CopyToAsync(buffer, ct).ConfigureAwait(false);
            }

            var bytes = buffer.ToArray();
            if (!await malwareScanner.IsCleanAsync(bytes, ct).ConfigureAwait(false))
            {
                throw DomainError.Named("evidence-malware-detected", "Uploaded evidence failed malware scanning and was rejected.");
            }

            buffer.Position = 0;
            var stored = await blobStorage.PutEvidenceAsync(tenantId, buffer, file.FileName, file.ContentType, ct).ConfigureAwait(false);
            return Results.Ok(stored);
        })).RequireAuthorization(auth).DisableAntiforgery();

        apiV1.MapGet("/tenants/{tenantId}/evidence/{*storageKey}", (
            string tenantId,
            string storageKey,
            HttpContext httpContext,
            IBlobStorage blobStorage,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = httpContext.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            var blob = await blobStorage.GetAsync(tenantId, storageKey, ct).ConfigureAwait(false);
            return blob is null ? Results.NotFound() : Results.File(blob.Content, blob.ContentType, blob.FileName);
        })).RequireAuthorization(auth);
    }

    public static void MapHealthAndDocumentApiEndpoints(
        this WebApplication app,
        bool usesMongo,
        BlobStorageOptions blobOptions)
    {
        app.MapGet("/health/live", () => Results.Ok(new
        {
            Status = "Healthy",
            TimestampUtc = DateTimeOffset.UtcNow
        }));

        async Task<IResult> CheckReadinessAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            if (!usesMongo)
            {
                return Results.Ok(new
                {
                    Status = "Healthy",
                    Storage = "InMemory",
                    BlobStorage = blobOptions.UsesS3 ? "S3" : "InMemory",
                    TimestampUtc = DateTimeOffset.UtcNow
                });
            }

            try
            {
                var store = services.GetRequiredService<MongoStore>();
                await store.PingAsync(cancellationToken).ConfigureAwait(false);
                return Results.Ok(new
                {
                    Status = "Healthy",
                    Storage = "MongoDB",
                    BlobStorage = blobOptions.UsesS3 ? "S3" : "InMemory",
                    TimestampUtc = DateTimeOffset.UtcNow
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Results.Json(
                    new
                    {
                        Status = "Unhealthy",
                        Storage = "MongoDB",
                        Error = ex.Message,
                        TimestampUtc = DateTimeOffset.UtcNow
                    },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }

        app.MapGet("/health/ready", CheckReadinessAsync);
        app.MapGet("/health", CheckReadinessAsync);

        var api = app.MapGroup("/api");
        api.MapGet("/documents", (IDocumentReadStore store) => Results.Ok(store.GetAllDocuments()));
        api.MapGet("/documents/{id:guid}", (Guid id, IDocumentReadStore store) =>
            store.GetDocument(id) is { } doc ? Results.Ok(doc) : Results.NotFound());
        api.MapGet("/documents/{id:guid}/events", (Guid id, IDocumentReadStore store) =>
            Results.Ok(store.GetAuditEventsForDocument(id)));
        api.MapGet("/events", (IDocumentReadStore store) => Results.Ok(store.GetAllAuditEvents()));
    }
}
