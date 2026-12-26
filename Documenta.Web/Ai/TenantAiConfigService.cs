using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;

namespace Documenta.Web.Ai;

public sealed class TenantAiConfigService(
    ITenantAiConfigStore configStore,
    AiPreVerificationOptions platformOptions,
    AiSecretProtector protector,
    IEntitlementEvaluator? entitlements = null)
{
    public async Task<EffectiveAiSettings> ResolveEffectiveAsync(string tenantId, CancellationToken ct = default)
    {
        var tenantOverride = await configStore.GetAsync(tenantId, ct).ConfigureAwait(false);
        if (tenantOverride is not null)
        {
            string? decryptedKey = null;
            if (!string.IsNullOrWhiteSpace(tenantOverride.EncryptedApiKey))
            {
                decryptedKey = protector.Unprotect(tenantOverride.EncryptedApiKey);
            }

            return new EffectiveAiSettings(
                Provider: tenantOverride.Provider,
                Endpoint: tenantOverride.Endpoint,
                Model: tenantOverride.Model,
                ApiKey: decryptedKey,
                ApiKeyHint: tenantOverride.ApiKeyHint,
                AzureDeployment: tenantOverride.AzureDeployment,
                AzureApiVersion: tenantOverride.AzureApiVersion,
                TimeoutSeconds: Math.Clamp(tenantOverride.TimeoutSeconds, 3, 120),
                AllowVision: tenantOverride.AllowVision,
                CustomInstructions: tenantOverride.CustomInstructions,
                IsTenantOverride: true,
                UpdatedByDisplayName: tenantOverride.UpdatedByDisplayName,
                UpdatedAtUtc: tenantOverride.UpdatedAtUtc,
                MonthlyTokenBudget: tenantOverride.MonthlyTokenBudget > 0
                    ? tenantOverride.MonthlyTokenBudget
                    : Math.Max(0, platformOptions.MonthlyTokenBudgetPerTenant));
        }

        var platformKey = string.IsNullOrWhiteSpace(platformOptions.ApiKey) ? null : platformOptions.ApiKey.Trim();
        var platformProvider = platformOptions.ParseProviderKind();
        var platformModel = string.IsNullOrWhiteSpace(platformOptions.Model) ? null : platformOptions.Model.Trim();

        var platformEndpoint = string.IsNullOrWhiteSpace(platformOptions.Endpoint) ? null : platformOptions.Endpoint.Trim();

        // Zero-config Managed OCR fallback (Gemini or OpenRouter/OpenAiCompatible) when tenant has no BYOAI key and plan includes ManagedOcr
        var hasManagedGemini = !string.IsNullOrWhiteSpace(platformOptions.PlatformManagedGeminiApiKey);
        var hasManagedOpenRouter = !string.IsNullOrWhiteSpace(platformOptions.PlatformManagedApiKey);
        if (platformProvider == AiProviderKind.Local
            && !platformOptions.LockToLocalOnly
            && (hasManagedGemini || hasManagedOpenRouter))
        {
            var managedEnabled = entitlements is null
                || (await entitlements.ResolveAsync(tenantId, ct: ct).ConfigureAwait(false)).HasFeature(EntitlementFeature.ManagedOcr);
            if (managedEnabled)
            {
                if (hasManagedGemini)
                {
                    platformProvider = AiProviderKind.Gemini;
                    platformModel = string.IsNullOrWhiteSpace(platformOptions.PlatformManagedGeminiModel)
                        ? "gemini-2.5-flash"
                        : platformOptions.PlatformManagedGeminiModel.Trim();
                    platformKey = platformOptions.PlatformManagedGeminiApiKey.Trim();
                }
                else
                {
                    platformProvider = Enum.TryParse<AiProviderKind>(platformOptions.PlatformManagedProvider?.Trim(), true, out var mp)
                        ? mp
                        : AiProviderKind.OpenAiCompatible;
                    platformEndpoint = string.IsNullOrWhiteSpace(platformOptions.PlatformManagedEndpoint)
                        ? "https://openrouter.ai/api/v1"
                        : platformOptions.PlatformManagedEndpoint.Trim();
                    platformModel = string.IsNullOrWhiteSpace(platformOptions.PlatformManagedModel)
                        ? "google/gemini-2.5-flash"
                        : platformOptions.PlatformManagedModel.Trim();
                    platformKey = platformOptions.PlatformManagedApiKey.Trim();
                }
            }
        }

        return new EffectiveAiSettings(
            Provider: platformProvider,
            Endpoint: platformEndpoint,
            Model: platformModel,
            ApiKey: platformKey,
            ApiKeyHint: platformKey is null ? null : AiSecretProtector.BuildHint(platformKey),
            AzureDeployment: string.IsNullOrWhiteSpace(platformOptions.AzureDeployment) ? null : platformOptions.AzureDeployment.Trim(),
            AzureApiVersion: string.IsNullOrWhiteSpace(platformOptions.AzureApiVersion) ? "2024-10-21" : platformOptions.AzureApiVersion.Trim(),
            TimeoutSeconds: Math.Clamp(platformOptions.TimeoutSeconds, 3, 120),
            AllowVision: platformOptions.AllowVision,
            CustomInstructions: null,
            IsTenantOverride: false,
            UpdatedByDisplayName: null,
            UpdatedAtUtc: null,
            MonthlyTokenBudget: Math.Max(0, platformOptions.MonthlyTokenBudgetPerTenant));
    }

    public async Task<TenantAiProviderConfigView> GetViewAsync(string tenantId, CancellationToken ct = default)
    {
        var eff = await ResolveEffectiveAsync(tenantId, ct).ConfigureAwait(false);
        return new TenantAiProviderConfigView(
            TenantId: SlugNormalizer.Normalize(tenantId),
            Provider: eff.Provider,
            Endpoint: eff.Endpoint,
            Model: eff.Model,
            HasApiKey: !string.IsNullOrWhiteSpace(eff.ApiKey),
            ApiKeyHint: eff.ApiKeyHint,
            AzureDeployment: eff.AzureDeployment,
            AzureApiVersion: eff.AzureApiVersion,
            TimeoutSeconds: eff.TimeoutSeconds,
            AllowVision: eff.AllowVision,
            CustomInstructions: eff.CustomInstructions,
            IsTenantOverride: eff.IsTenantOverride,
            PlatformAirGapLocked: platformOptions.LockToLocalOnly,
            UpdatedByDisplayName: eff.UpdatedByDisplayName,
            UpdatedAtUtc: eff.UpdatedAtUtc,
            MonthlyTokenBudget: eff.MonthlyTokenBudget);
    }

    public async Task<TenantAiProviderConfigView> SaveTenantConfigAsync(
        string tenantId,
        UpdateTenantAiConfigRequest request,
        TenantActorContext actor,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);
        AiEndpointSecurityGuard.ValidateProviderAndEndpoint(request.Provider, request.Endpoint, platformOptions);

        if (request.Provider == AiProviderKind.AzureOpenAi && string.IsNullOrWhiteSpace(request.AzureDeployment))
        {
            throw DomainError.Named("invalid-ai-config", "AzureDeployment is required when using AzureOpenAi.");
        }

        if (request.CustomInstructions is { Length: > 1000 })
        {
            throw DomainError.Named("invalid-ai-config", "CustomInstructions cannot exceed 1000 characters.");
        }

        var existing = await configStore.GetAsync(tenantId, ct).ConfigureAwait(false);
        string? encryptedKey;
        string? keyHint;

        if (request.ClearApiKey)
        {
            encryptedKey = null;
            keyHint = null;
        }
        else if (!string.IsNullOrWhiteSpace(request.ApiKey))
        {
            (encryptedKey, keyHint) = protector.Protect(request.ApiKey);
        }
        else
        {
            encryptedKey = existing?.EncryptedApiKey;
            keyHint = existing?.ApiKeyHint;
        }

        var requiresKey = request.Provider is AiProviderKind.Gemini or AiProviderKind.Anthropic or AiProviderKind.AzureOpenAi;
        if (requiresKey && string.IsNullOrWhiteSpace(encryptedKey))
        {
            throw DomainError.Named(
                "missing-ai-api-key",
                "An API key is required for provider '{0}'.",
                request.Provider);
        }

        var saved = new TenantAiProviderConfig(
            TenantId: SlugNormalizer.Normalize(tenantId),
            Provider: request.Provider,
            Endpoint: string.IsNullOrWhiteSpace(request.Endpoint) ? null : request.Endpoint.Trim(),
            Model: string.IsNullOrWhiteSpace(request.Model) ? DefaultModelFor(request.Provider) : request.Model.Trim(),
            EncryptedApiKey: encryptedKey,
            ApiKeyHint: keyHint,
            AzureDeployment: string.IsNullOrWhiteSpace(request.AzureDeployment) ? null : request.AzureDeployment.Trim(),
            AzureApiVersion: string.IsNullOrWhiteSpace(request.AzureApiVersion) ? "2024-10-21" : request.AzureApiVersion.Trim(),
            TimeoutSeconds: Math.Clamp(request.TimeoutSeconds, 3, 120),
            AllowVision: request.AllowVision,
            CustomInstructions: string.IsNullOrWhiteSpace(request.CustomInstructions) ? null : request.CustomInstructions.Trim(),
            UpdatedByActorId: actor.ActorId,
            UpdatedByDisplayName: actor.DisplayName,
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            MonthlyTokenBudget: Math.Max(0, request.MonthlyTokenBudget));

        await configStore.SaveAsync(saved, ct).ConfigureAwait(false);
        return await GetViewAsync(tenantId, ct).ConfigureAwait(false);
    }

    public async Task<TenantAiProviderConfigView> ResetTenantConfigAsync(
        string tenantId,
        TenantActorContext actor,
        CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);
        await configStore.DeleteAsync(tenantId, ct).ConfigureAwait(false);
        return await GetViewAsync(tenantId, ct).ConfigureAwait(false);
    }

    public static string DefaultModelFor(AiProviderKind provider) => provider switch
    {
        AiProviderKind.Ollama => "documenta-ocr",
        AiProviderKind.OpenAiCompatible => "gpt-4o-mini",
        AiProviderKind.AzureOpenAi => "gpt-4o-mini",
        AiProviderKind.Gemini => "gemini-2.5-flash",
        AiProviderKind.Anthropic => "claude-3-5-haiku-latest",
        _ => "heuristic-local"
    };
}

