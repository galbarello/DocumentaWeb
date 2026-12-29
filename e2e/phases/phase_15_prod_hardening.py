"""Phase 15: Production Hardening, Security Headers, Health Probes & JWKS Readiness."""
from __future__ import annotations

from client import E2EContext

PHASE_TITLE = "Production Hardening, Security Headers, Health Probes & JWKS Readiness"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []

    # 1. Liveness & readiness probes
    live = ctx.client.request("GET", "/health/live")
    assert live.status == 200, f"Unexpected /health/live status: {live.status}"
    ready = ctx.client.request("GET", "/health/ready")
    assert ready.status == 200, f"Unexpected /health/ready status: {ready.status}"
    checks.append("hardening.health_probes_ok")

    # 2. Security headers on HTTP responses
    headers_lower = {k.lower(): v for k, v in live.headers.items()}
    assert headers_lower.get("x-content-type-options", "").lower() == "nosniff", (
        f"Missing X-Content-Type-Options: nosniff ({headers_lower})"
    )
    assert headers_lower.get("x-frame-options", "").upper() in ("DENY", "SAMEORIGIN"), (
        f"Missing X-Frame-Options ({headers_lower})"
    )
    checks.append("hardening.security_headers_ok")

    # 3. ES256 Gate JWKS endpoint publishes at least 1 public key
    jwks = ctx.client.json("GET", f"/.well-known/gate-jwks/{ctx.tenant_id}")
    keys = jwks.get("keys", [])
    assert isinstance(keys, list) and len(keys) >= 1, f"Expected >= 1 JWKS key: {jwks}"
    assert keys[0].get("kty") == "EC" and keys[0].get("crv") == "P-256", f"Unexpected JWKS key: {keys[0]}"
    checks.append("hardening.es256_jwks_published")

    return checks
