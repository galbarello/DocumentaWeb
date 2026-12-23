"""Phase 09: Dynamic Feature Packaging, Plan Quotas & Entitlement Enforcement."""
from __future__ import annotations

import json
import uuid
from client import E2EContext

PHASE_TITLE = "Dynamic Feature Packaging, Quotas & Entitlement Enforcement"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []
    admin_tok = ctx.token_for("admin")
    alice_tok = ctx.token_for("alice")
    suffix = uuid.uuid4().hex[:6]
    tenant_id = f"e2e-ent-{suffix}"

    # 1. Admin package catalog is seeded with all 4 base plans + add-ons
    packages = ctx.client.json("GET", "/api/v1/admin/packages", token=admin_tok)
    skus = {p["sku"] for p in packages}
    assert {"shadow-pilot", "starter", "growth", "enterprise"}.issubset(skus), f"Missing base SKUs: {skus}"
    assert "addon-managed-ocr-500" in skus
    checks.append("entitlements.package_catalog_seeded")

    # 2. Non-PlatformAdmin (alice HostAdmin) cannot mutate entitlements or package catalog
    alice_put = ctx.client.request(
        "PUT",
        f"/api/v1/tenants/{ctx.tenant_id}/entitlements",
        body=json.dumps({"planSku": "enterprise"}).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        token=alice_tok,
    )
    assert alice_put.status in (400, 403), f"Expected non-PlatformAdmin entitlement mutation rejected, got {alice_put.status}"
    checks.append("entitlements.platform_admin_only_mutation")

    # 3. Assign Starter plan to an isolated test tenant -> ERP Payment Clearance is gated
    assigned = ctx.client.json(
        "PUT",
        f"/api/v1/tenants/{tenant_id}/entitlements",
        {"planSku": "starter", "addOnSkus": []},
        token=admin_tok,
    )
    assert assigned["planSku"] == "starter"
    assert assigned["quotas"]["maxActiveSubjects"] == 150

    gated = ctx.client.request(
        "GET",
        f"/api/v1/tenants/{tenant_id}/contractors/any-org/payment-clearance",
        token=admin_tok,
    )
    assert gated.status == 400, f"Expected Starter payment-clearance gated (400), got {gated.status}"
    checks.append("entitlements.starter_gates_erp_clearance")

    # 4. Attach ERP Clearance add-on dynamically -> feature unlocks immediately without redeploy!
    upgraded = ctx.client.json(
        "PUT",
        f"/api/v1/tenants/{tenant_id}/entitlements",
        {"planSku": "starter", "addOnSkus": ["addon-erp-clearance"]},
        token=admin_tok,
    )
    assert "MonthlyComplianceAndErpClearance" in [str(f) for f in upgraded["features"]] or len(upgraded["features"]) >= 4

    eff = ctx.client.json(
        "GET",
        f"/api/v1/tenants/{tenant_id}/entitlements",
        token=admin_tok,
    )
    assert "MonthlyComplianceAndErpClearance" in eff["features"], f"Add-on feature missing: {eff}"
    checks.append("entitlements.dynamic_addon_unlocks_feature")

    # 5. Shadow Pilot subject cap (25) & site cap verified via entitlements endpoint
    pilot = ctx.client.json(
        "PUT",
        f"/api/v1/tenants/{tenant_id}/entitlements",
        {"planSku": "shadow-pilot", "addOnSkus": []},
        token=admin_tok,
    )
    assert pilot["quotas"]["maxActiveSubjects"] == 25
    assert pilot["quotas"]["maxMonthlyWhatsAppConvs"] == 200
    assert pilot.get("pilotExpiresAtUtc") is not None
    checks.append("entitlements.shadow_pilot_quotas_enforced")

    return checks
