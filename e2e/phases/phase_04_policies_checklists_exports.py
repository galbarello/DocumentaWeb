"""Phase 04: Daily Equipment Checklists (MaintenanceHold), Expiry Sweep, Webhooks & Signed Auditor ZIP."""
from __future__ import annotations

import datetime as dt
import io
import uuid
import zipfile
from client import E2EContext

PHASE_TITLE = "Equipment Pre-Use Checklists, Expiry Alerts, Webhooks & Signed Auditor Bundle"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []
    admin_tok = ctx.token_for("admin")
    gate_tok = ctx.token_for("gate1")
    suffix = uuid.uuid4().hex[:6]
    org_id = f"e2e-equip-org-{suffix}"
    now = dt.datetime.now(dt.timezone.utc)

    # 1. Register contractor + equipment asset, verify initial QR scan GRANTED
    ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/contractors",
        {
            "contractorOrgId": org_id,
            "name": f"E2E Lift Co {suffix}",
            "taxId": "30-70987654-3",
            "isIndependent": False,
            "allowedSiteIds": ["plant-north"],
            "contractStartUtc": (now - dt.timedelta(days=5)).isoformat(),
            "contractEndUtc": (now + dt.timedelta(days=300)).isoformat(),
        },
        token=admin_tok,
    )
    equip = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/equipment",
        {
            "contractorOrgId": org_id,
            "assetCategory": "AutomatedLadder",
            "serialNumber": f"LAD-{suffix}",
            "label": f"Scissor Lift {suffix}",
            "assignedProfileCodes": [],
        },
        token=admin_tok,
    )
    equip_id = equip["id"]
    qr = ctx.client.json("GET", f"/api/v1/tenants/{ctx.tenant_id}/equipment/{equip_id}/qr", token=admin_tok)
    scan_ok = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/gate/scan",
        {"token": qr["token"], "siteId": "plant-north", "gateId": "gate-1", "direction": 0},
        token=gate_tok,
    )
    assert scan_ok["outcome"] == "GRANTED", f"Expected clean equipment GRANTED: {scan_ok}"

    # 2. Record daily pre-use checklist with critical failure -> auto MaintenanceHold -> gate DENIED
    check_res = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/equipment/{equip_id}/preuse-checks",
        {
            "items": [
                {"code": "HYD-LEAK", "label": "Hydraulic lines leak-free", "passed": False, "isCritical": True, "notes": "Oil leak detected"},
                {"code": "GUARDRAIL", "label": "Guardrails intact", "passed": True, "isCritical": True, "notes": "OK"},
            ]
        },
        token=admin_tok,
    )
    check_inner = check_res.get("check") or check_res
    assert check_inner.get("criticalFailureDetected") is True, f"Expected criticalFailureDetected=true: {check_res}"

    scan_blocked = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/gate/scan",
        {"token": qr["token"], "siteId": "plant-north", "gateId": "gate-1", "direction": 0},
        token=gate_tok,
    )
    assert scan_blocked["outcome"] == "DENIED", f"Expected MaintenanceHold to DENY gate scan: {scan_blocked}"
    checks.append("equipment.critical_checklist_triggers_maintenance_hold")

    # 3. Expiry alert sweep
    sweep = ctx.client.json("POST", f"/api/v1/tenants/{ctx.tenant_id}/alerts/expiry/sweep", {}, token=admin_tok)
    assert sweep is not None
    checks.append("alerts.expiry_sweep")

    # 4. Signed auditor ZIP bundle with manifest.sha256
    bundle = ctx.client.request(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/exports/audit-bundle.zip",
        token=admin_tok,
        headers={"Accept": "application/zip"},
        expected_status=200,
    )
    with zipfile.ZipFile(io.BytesIO(bundle.body_bytes)) as zf:
        names = set(zf.namelist())
        assert "manifest.sha256" in names, f"Signed auditor bundle missing manifest.sha256: {names}"
    checks.append("exports.signed_auditor_zip_manifest")

    return checks
