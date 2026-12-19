"""Phase 02: Multi-Tenant AuthN/AuthZ, Refresh-Token Replay Detection, Invitations & Tenant Isolation."""
from __future__ import annotations

import uuid
from client import E2EContext

PHASE_TITLE = "Multi-Tenant AuthN/AuthZ, Refresh Replay Detection, Invitations & Isolation"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []

    # 1. PBKDF2 login & /auth/me
    admin_pair = ctx.client.login("admin")
    admin_tok = admin_pair["accessToken"]
    refresh_1 = admin_pair["refreshToken"]
    me = ctx.client.json("GET", "/api/v1/auth/me", token=admin_tok, expected_status=200)
    assert (me.get("actorId") or me.get("username")) == "admin", f"Unexpected /auth/me: {me}"
    checks.append("auth.login_and_me")

    # 2. Refresh token rotation + replay attack detection (reusing refresh_1 must fail!)
    rotated = ctx.client.json("POST", "/api/v1/auth/refresh", {"refreshToken": refresh_1}, expected_status=200)
    assert rotated["accessToken"] and rotated["refreshToken"] != refresh_1, "Refresh token did not rotate"
    replay = ctx.client.request("POST", "/api/v1/auth/refresh", {"refreshToken": refresh_1})
    assert replay.status in (401, 403), f"Expected replay rejection 401/403, got {replay.status}"
    checks.append("auth.refresh_rotation_and_replay_detection")

    # 3. Single-use invitation create -> inspect -> redeem -> login
    suffix = uuid.uuid4().hex[:8]
    invite = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/invitations",
        {
            "email": f"e2e.{suffix}@apex.example",
            "targetDisplayName": f"E2E Contractor {suffix}",
            "gatePassRoles": [5],  # ContractorWorker
            "contractorOrgId": "apex-contractors",
            "expiresInHours": 24,
        },
        token=admin_tok,
        expected_status=(200, 201),
    )
    raw_token = invite.get("rawToken") or invite.get("RawToken") or invite.get("token")
    assert raw_token, f"Invitation did not return rawToken: {invite}"

    preview = ctx.client.json("GET", f"/api/v1/invitations/{raw_token}", expected_status=200)
    assert preview.get("tenantId") == ctx.tenant_id
    new_user = f"e2e.worker.{suffix}"
    ctx.client.json(
        "POST",
        f"/api/v1/invitations/{raw_token}/redeem",
        {"username": new_user, "displayName": f"E2E Worker {suffix}", "password": "StrongE2ePassword!2026"},
        expected_status=(200, 201),
    )
    # Re-redeeming single-use token must fail
    reuse = ctx.client.request(
        "POST",
        f"/api/v1/invitations/{raw_token}/redeem",
        {"username": f"{new_user}.dup", "displayName": "Dup", "password": "StrongE2ePassword!2026"},
    )
    assert reuse.status in (400, 404, 409), f"Expected single-use invite block, got {reuse.status}"
    worker_tok = ctx.client.login(new_user, "StrongE2ePassword!2026")["accessToken"]
    checks.append("auth.single_use_invitation")

    # 4. RBAC & Cross-Tenant Isolation (use tenant-scoped reviewer 'bob', not PlatformAdmin 'admin')
    forbidden_admin = ctx.client.request("GET", f"/api/v1/tenants/{ctx.tenant_id}/users", token=worker_tok)
    assert forbidden_admin.status in (401, 403), f"ContractorWorker accessed host /users: {forbidden_admin.status}"

    bob_tok = ctx.token_for("bob")
    cross_tenant = ctx.client.request("GET", "/api/v1/tenants/other-tenant-isolated/summary", token=bob_tok)
    assert cross_tenant.status in (403, 404), f"Cross-tenant read allowed for tenant-scoped actor: {cross_tenant.status}"
    checks.append("auth.rbac_and_cross_tenant_isolation")

    return checks
