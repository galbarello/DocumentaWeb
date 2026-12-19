"""Phase 01: Core Runtime Health, Blazor Static Assets, CQRS Persistence & Security Headers."""
from __future__ import annotations

from client import E2EContext

PHASE_TITLE = "Core Runtime Health, Blazor Static Assets & CQRS Event Persistence"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []

    live = ctx.client.json("GET", "/health/live", expected_status=200)
    assert (live.get("status") or live.get("Status")) == "Healthy", f"Unexpected /health/live: {live}"
    checks.append("health.live")

    ready = ctx.client.json("GET", "/health/ready", expected_status=200)
    assert (ready.get("status") or ready.get("Status")) == "Healthy", f"Unexpected /health/ready: {ready}"
    assert (ready.get("storage") or ready.get("Storage")) == "MongoDB", f"Expected MongoDB storage: {ready}"
    assert (ready.get("blobStorage") or ready.get("BlobStorage")) == "S3", f"Expected S3 MinIO blob storage: {ready}"
    checks.append("health.ready.mongo_and_s3")

    blazor_js = ctx.client.request("GET", "/_framework/blazor.web.js", expected_status=200)
    assert len(blazor_js.body_bytes) > 1000, "blazor.web.js static asset unexpectedly small"
    checks.append("blazor.static_assets")

    home = ctx.client.request("GET", "/", headers={"Accept": "text/html"}, expected_status=200)
    hdrs_lower = {k.lower(): v for k, v in home.headers.items()}
    assert hdrs_lower.get("x-content-type-options", "").lower() == "nosniff", "Missing X-Content-Type-Options"
    assert "x-frame-options" in hdrs_lower or "content-security-policy" in hdrs_lower, "Missing framing security header"
    checks.append("http.security_headers")

    docs = ctx.client.json("GET", "/api/documents", expected_status=200)
    assert isinstance(docs, list), f"Expected list from /api/documents, got {type(docs)}"
    checks.append("cqrs.documents_read_api")

    return checks
