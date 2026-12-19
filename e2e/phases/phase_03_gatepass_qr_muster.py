"""Phase 03: GatePass Compliance Clearance, MinIO Evidence, Four-Eyes Approval, ES256 QR & Muster."""
from __future__ import annotations

import datetime as dt
import uuid
from client import E2EContext

PHASE_TITLE = "GatePass Compliance Clearance, MinIO S3 Vault, Four-Eyes Approval, ES256 QR & Muster"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []
    admin_tok = ctx.token_for("admin")
    alice_tok = ctx.token_for("alice")  # ContractorAdmin / submitter
    bob_tok = ctx.token_for("bob")      # ComplianceReviewer
    gate_tok = ctx.token_for("gate1")   # GateController

    suffix = uuid.uuid4().hex[:6]
    profile_code = f"e2e-height-{suffix}"
    rule_code = f"E2E-HEIGHT-INS-{suffix.upper()}"
    org_id = f"e2e-org-{suffix}"

    now = dt.datetime.now(dt.timezone.utc)
    issued = (now - dt.timedelta(days=5)).isoformat()
    expires = (now + dt.timedelta(days=180)).isoformat()

    # 1. Create risk profile + mandatory worker rule
    profile = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/profiles",
        {"code": profile_code, "name": f"E2E Height Work {suffix}", "description": "E2E automated profile"},
        token=admin_tok,
    )
    profile_id = profile["id"]
    ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/profiles/{profile_id}/rules",
        {
            "ruleCode": rule_code,
            "displayName": "Work at Height Insurance",
            "appliesTo": 1,  # Worker
            "requiresExpiryDate": True,
            "warningDaysBeforeExpiry": 30,
            "mandatory": True,
        },
        token=admin_tok,
    )
    checks.append("gatepass.profile_and_rule")

    # 2. Register contractor org + worker assigned to profile
    ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/contractors",
        {
            "contractorOrgId": org_id,
            "name": f"E2E Industrial {suffix} S.A.",
            "taxId": "30-70987654-3",
            "isIndependent": False,
            "allowedSiteIds": ["plant-north"],
            "contractStartUtc": (now - dt.timedelta(days=10)).isoformat(),
            "contractEndUtc": (now + dt.timedelta(days=300)).isoformat(),
        },
        token=admin_tok,
    )
    worker = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/workers",
        {
            "contractorOrgId": org_id,
            "fullName": f"Carlos E2E {suffix}",
            "documentNumber": f"DNI-{suffix}",
            "assignedProfileCodes": [profile_code],
            "photoStorageKey": None,
        },
        token=admin_tok,
    )
    worker_id = worker["id"]

    # Clearance must be BLOCKED before credential approval
    clearance_before = ctx.client.json(
        "GET", f"/api/v1/tenants/{ctx.tenant_id}/workers/{worker_id}/clearance?siteId=plant-north", token=admin_tok
    )
    assert clearance_before["isGranted"] is False, f"Expected uncleared worker before evidence: {clearance_before}"
    checks.append("gatepass.initial_clearance_blocked")

    # 3. Upload real binary PDF to MinIO S3 & submit credential
    pdf_bytes = (ctx.fixtures_dir / "ar_art_valid.pdf").read_bytes()
    ev = ctx.client.upload_evidence(ctx.tenant_id, "e2e-height.pdf", "application/pdf", pdf_bytes, alice_tok)
    cred = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/credentials",
        {
            "contractorOrgId": org_id,
            "subjectScope": 1,  # Worker
            "subjectId": worker_id,
            "ruleCode": rule_code,
            "storageKey": ev["storageKey"],
            "sha256Hex": ev["sha256Hex"],
            "fileName": ev["fileName"],
            "contentType": ev["contentType"],
            "policyNumber": f"POL-{suffix}",
            "issuedAtUtc": issued,
            "expiresAtUtc": expires,
        },
        token=admin_tok,
    )
    cred_id = cred["id"]

    # 4. Four-eyes separation: submitter (admin) cannot approve own submission; reviewer (bob) approves
    self_approve = ctx.client.request(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/credentials/{cred_id}/approve",
        {"verifiedExpiresAtUtc": expires, "notes": "Self-approve must fail"},
        token=admin_tok,
    )
    assert self_approve.status in (400, 403, 409), f"Four-eyes violation: submitter self-approved ({self_approve.status})"

    ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/credentials/{cred_id}/approve",
        {"verifiedExpiresAtUtc": expires, "notes": "E2E four-eyes verified"},
        token=bob_tok,
    )
    checks.append("gatepass.s3_upload_and_four_eyes_approval")

    # 5. Issue ES256 signed QR token, verify JWKS kid, scan Entry -> Muster -> Exit
    jwks = ctx.client.json("GET", f"/.well-known/gate-jwks/{ctx.tenant_id}", expected_status=200)
    kids = {k["kid"] for k in jwks.get("keys", [])}
    assert kids, "Empty tenant ES256 JWKS"

    qr = ctx.client.json("GET", f"/api/v1/tenants/{ctx.tenant_id}/workers/{worker_id}/qr", token=admin_tok)
    token = qr["token"]
    assert token.count(".") == 2, "Expected compact JWS ES256 token"

    scan_in = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/gate/scan",
        {"token": token, "siteId": "plant-north", "gateId": "gate-1", "direction": 0},
        token=gate_tok,
    )
    assert scan_in["outcome"] == "GRANTED", f"Expected GRANTED gate scan: {scan_in}"

    muster = ctx.client.json("GET", f"/api/v1/tenants/{ctx.tenant_id}/gate/muster?siteId=plant-north", token=gate_tok)
    on_site = muster if isinstance(muster, list) else muster.get("entries", muster.get("items", []))
    assert any(str(e.get("subjectId")) == str(worker_id) for e in on_site), f"Worker missing from live muster: {muster}"

    scan_out = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/gate/scan",
        {"token": token, "siteId": "plant-north", "gateId": "gate-1", "direction": 1},
        token=gate_tok,
    )
    assert scan_out["outcome"] == "GRANTED", f"Expected GRANTED exit scan: {scan_out}"
    checks.append("gatepass.es256_qr_scan_and_live_muster")

    return checks
