using System.Net;
using System.Net.Sockets;
using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Domain;

namespace Documenta.Web.Ai;

/// <summary>
/// Enforces air-gap lock, SSRF protection (cloud metadata / private IP blocking), and host allowlisting
/// for tenant-configured BYOAI endpoints.
/// </summary>
public static class AiEndpointSecurityGuard
{
    private static readonly HashSet<string> CloudMetadataHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "169.254.169.254",
        "169.254.170.2",
        "metadata.google.internal",
        "metadata.goog",
        "metadata",
        "instance-data"
    };

    public static void ValidateProviderAndEndpoint(
        AiProviderKind provider,
        string? endpoint,
        AiPreVerificationOptions platformOptions)
    {
        ArgumentNullException.ThrowIfNull(platformOptions);

        if (platformOptions.LockToLocalOnly && provider is not (AiProviderKind.Local or AiProviderKind.Ollama))
        {
            throw DomainError.Named(
                "ai-airgap-locked",
                "This Documenta deployment is locked to local/air-gapped AI providers only (Local or Ollama). External cloud provider '{0}' is blocked by platform policy.",
                provider);
        }

        if (provider == AiProviderKind.Local)
        {
            return;
        }

        var requiresExplicitEndpoint = provider is AiProviderKind.Ollama
            or AiProviderKind.OpenAiCompatible
            or AiProviderKind.AzureOpenAi;

        if (string.IsNullOrWhiteSpace(endpoint))
        {
            if (requiresExplicitEndpoint)
            {
                throw DomainError.Named(
                    "invalid-ai-endpoint",
                    "An HTTP(S) endpoint URL is required for provider '{0}'.",
                    provider);
            }

            // Gemini & Anthropic default to their official HTTPS endpoints when Endpoint is blank.
            return;
        }

        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw DomainError.Named(
                "invalid-ai-endpoint",
                "AI endpoint '{0}' must be a valid absolute http:// or https:// URL.",
                endpoint);
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw DomainError.Named(
                "invalid-ai-endpoint",
                "AI endpoint URL must not embed credentials in userinfo; use the API Key field instead.");
        }

        var host = uri.IdnHost;
        if (CloudMetadataHosts.Contains(host))
        {
            throw DomainError.Named(
                "ssrf-blocked",
                "AI endpoint host '{0}' is blocked for security reasons (cloud metadata service).",
                host);
        }

        if (platformOptions.AllowedHosts.Count > 0
            && !platformOptions.AllowedHosts.Any(allowed =>
                string.Equals(allowed.Trim(), host, StringComparison.OrdinalIgnoreCase)
                || (allowed.Trim().StartsWith("*.", StringComparison.Ordinal)
                    && host.EndsWith(allowed.Trim()[1..], StringComparison.OrdinalIgnoreCase))))
        {
            throw DomainError.Named(
                "ai-host-not-allowed",
                "AI endpoint host '{0}' is not in the platform AllowedHosts allowlist.",
                host);
        }

        var isPrivateOrLocal = IsPrivateOrLoopbackHost(host);
        if (isPrivateOrLocal && !platformOptions.AllowPrivateNetworkEndpoints)
        {
            throw DomainError.Named(
                "ssrf-blocked",
                "AI endpoint host '{0}' targets a private or loopback network address, which is disabled by platform policy.",
                host);
        }

        if (!isPrivateOrLocal && uri.Scheme == Uri.UriSchemeHttp && !platformOptions.AllowInsecureHttpEndpoints)
        {
            throw DomainError.Named(
                "insecure-ai-endpoint",
                "External AI endpoint '{0}' must use HTTPS.",
                endpoint);
        }
    }

    public static bool IsPrivateOrLoopbackHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return true;
        }

        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || !host.Contains('.', StringComparison.Ordinal))
        {
            // Single-label DNS names (e.g. "ai-model", "ollama") are Docker/VPC internal services.
            return true;
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            return IsPrivateOrLinkLocalIp(ip);
        }

        return false;
    }

    public static bool IsPrivateOrLinkLocalIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10
                || b[0] == 127
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return ip.IsIPv6LinkLocal
                || ip.IsIPv6SiteLocal
                || (b[0] & 0xfe) == 0xfc; // fc00::/7 Unique Local (includes fd00:ec2::254)
        }

        return false;
    }
}
