"""Phase 11: Per-Tenant Projection Epoch & Conditional ETag (304 Not Modified) Caching."""
from __future__ import annotations

import uuid
from client import E2EContext

PHASE_TITLE = "Per-Tenant Projection Epoch & Conditional ETag (304 Not Modified)"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []
    admin_tok = ctx.token_for("admin")
    suffix = uuid.uuid4().hex[:6]

    # 1. First GET /summary returns 200 OK with weak ETag and Cache-Control: private, no-cache
    r1 = ctx.client.request("GET", f"/api/v1/tenants/{ctx.tenant_id}/summary", token=admin_tok, expected_status=200)
    etag1 = r1.headers.get("etag") or r1.headers.get("ETag")
    cc = (r1.headers.get("cache-control") or r1.headers.get("Cache-Control") or "").lower()
    assert etag1 and etag1.startswith('W/"'), f"Missing weak ETag on /summary: {r1.headers}"
    assert "private" in cc and "no-cache" in cc, f"Expected Cache-Control: private, no-cache, got: {cc}"
    checks.append("etag.summary_returns_weak_etag_and_private_no_cache")

    # 2. Repeat GET /summary with If-None-Match -> 304 Not Modified with empty body
    r2 = ctx.client.request(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/summary",
        headers={"If-None-Match": etag1},
        token=admin_tok,
        expected_status=304,
    )
    assert len(r2.body_bytes) == 0, f"Expected 0-byte body on 304, got {len(r2.body_bytes)}"
    checks.append("etag.if_none_match_returns_304_zero_body")

    # 3. Mutate tenant projection (register contractor org) -> stale ETag returns 200 OK with bumped ETag!
    ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/contractors",
        {
            "contractorOrgId": f"e2e-etag-org-{suffix}",
            "name": f"ETag Test {suffix} SRL",
            "taxId": "30-71122334-3",
            "isIndependent": False,
            "allowedSiteIds": ["plant-north"],
        },
        token=admin_tok,
    )

    r3 = ctx.client.request(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/summary",
        headers={"If-None-Match": etag1},
        token=admin_tok,
        expected_status=200,
    )
    etag3 = r3.headers.get("etag") or r3.headers.get("ETag")
    assert etag3 and etag3 != etag1, f"Expected bumped ETag after mutation, still got {etag3}"
    checks.append("etag.mutation_invalidates_etag_immediately")

    return checks
