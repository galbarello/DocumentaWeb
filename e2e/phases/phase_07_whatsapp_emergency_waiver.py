"""Phase 07: 1-Tap WhatsApp 72h Emergency Waiver Escalation & HostAdmin Four-Eyes Resolution."""
from __future__ import annotations

import datetime as dt
import json
import uuid
from client import E2EContext, hmac_sha256_hex

PHASE_TITLE = "1-Tap WhatsApp 72h Emergency Waiver Escalation & HostAdmin Resolution"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []
    admin_tok = ctx.token_for("admin")
    bob_tok = ctx.token_for("bob")
    suffix = uuid.uuid4().hex[:6]
    now = dt.datetime.now(dt.timezone.utc)

    # 1. Provision contractor org + worker assigned to a risk profile with missing credential
    org_id = f"e2e-waiver-org-{suffix}"
    ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/contractors",
        {
            "contractorOrgId": org_id,
            "name": f"E2E Waiver Crew {suffix}",
            "taxId": "30-71122334-3",
            "isIndependent": False,
            "allowedSiteIds": ["plant-north"],
            "contractStartUtc": (now - dt.timedelta(days=5)).isoformat(),
            "contractEndUtc": (now + dt.timedelta(days=180)).isoformat(),
        },
        token=admin_tok,
    )

    profile_code = f"e2e-waiv-{suffix}"
    rule_code = f"WAIV-ART-{suffix.upper()}"
    profile = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/profiles",
        {
            "code": profile_code,
            "name": "E2E Emergency Waiver Test Profile",
            "description": "E2E emergency waiver profile",
        },
        token=admin_tok,
    )
    profile_id = profile["id"]
    ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/profiles/{profile_id}/rules",
        {
            "ruleCode": rule_code,
            "displayName": "ART Certificate (Blurry Scan Test)",
            "appliesTo": 1,  # Worker
            "requiresExpiryDate": True,
            "warningDaysBeforeExpiry": 15,
            "mandatory": True,
        },
        token=admin_tok,
    )

    worker = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/workers",
        {
            "contractorOrgId": org_id,
            "fullName": f"Chofer Urgente {suffix}",
            "documentNumber": f"34{uuid.uuid4().int % 1000000:06d}",
            "assignedProfileCodes": [profile_code],
        },
        token=admin_tok,
    )
    worker_id = worker["id"]

    # Confirm worker is initially DENIED at the gate
    before = ctx.client.json(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/workers/{worker_id}/clearance",
        token=admin_tok,
    )
    assert before.get("isGranted") is False, f"Expected worker initially denied: {before}"
    checks.append("waiver.worker_initially_denied")

    # 2. Submit a borderline credential (unapproved) and escalate a 72h Emergency Waiver request
    pdf_bytes = (ctx.fixtures_dir / "ar_art_missing_norep.pdf").read_bytes()
    ev = ctx.client.upload_evidence(ctx.tenant_id, "blurry-art-0600am.pdf", "application/pdf", pdf_bytes, admin_tok)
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
            "policyNumber": f"POL-WAIV-{suffix}",
            "issuedAtUtc": (now - dt.timedelta(days=2)).isoformat(),
            "expiresAtUtc": (now + dt.timedelta(days=180)).isoformat(),
        },
        token=admin_tok,
    )
    cred_id = cred["id"]

    waiver_req = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/waiver-requests",
        {
            "credentialId": cred_id,
            "requestedHours": 72,
            "reason": "06:00 AM gate-line blurry OCR escalation",
        },
        token=admin_tok,
        expected_status=201,
    )
    req_id = waiver_req["id"]
    assert waiver_req.get("status") == 0 or waiver_req.get("status") == "Pending"

    # Idempotency check: duplicate request for same credential returns same ID
    waiver_dup = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/waiver-requests",
        {"credentialId": cred_id, "requestedHours": 72},
        token=admin_tok,
        expected_status=201,
    )
    assert waiver_dup["id"] == req_id, "Duplicate waiver request should be idempotent"
    checks.append("waiver.escalation_created_and_idempotent")

    # 3. Verify pending queue returns the escalation
    pending = ctx.client.json(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/waiver-requests?status=Pending",
        token=admin_tok,
    )
    assert any(item["id"] == req_id for item in pending), f"Pending queue missing {req_id}"
    checks.append("waiver.pending_queue_visible")

    # 4. Enforce HostAdmin sovereignty: ComplianceReviewer (bob) cannot approve emergency waivers
    bob_resp = ctx.client.request(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/waiver-requests/{req_id}/approve",
        body=json.dumps({"durationHours": 72}).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        token=bob_tok,
    )
    assert bob_resp.status in (400, 403), f"Expected non-HostAdmin approval rejected, got {bob_resp.status}"
    checks.append("waiver.non_hostadmin_forbidden")

    # 5. HostAdmin approves 72h emergency waiver -> worker clearance flips to GRANTED with UsedTemporaryWaiver
    approved = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/waiver-requests/{req_id}/approve",
        {"durationHours": 72, "justification": "Approved by plant HSE director for 06:00 AM shift"},
        token=admin_tok,
    )
    assert approved.get("waiverExpiresAtUtc") is not None

    after = ctx.client.json(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/workers/{worker_id}/clearance",
        token=admin_tok,
    )
    assert after.get("isGranted") is True, f"Expected worker GRANTED after 72h waiver: {after}"
    assert after.get("usedTemporaryWaiver") is True, f"Expected usedTemporaryWaiver=True: {after}"
    checks.append("waiver.hostadmin_approved_and_clearance_unblocked")

    # 6. Verify HMAC-signed Meta interactive button_reply webhook payload is accepted cleanly
    btn_payload = json.dumps(
        {
            "object": "whatsapp_business_account",
            "entry": [
                {
                    "changes": [
                        {
                            "value": {
                                "messages": [
                                    {
                                        "id": f"e2e-btn-{suffix}",
                                        "from": "5491155009988",
                                        "type": "interactive",
                                        "interactive": {
                                            "type": "button_reply",
                                            "button_reply": {"id": "waiver:72h", "title": "Pedir excepción 72h"},
                                        },
                                    }
                                ]
                            }
                        }
                    ]
                }
            ],
        }
    ).encode("utf-8")
    sig = hmac_sha256_hex(ctx.whatsapp_secret, btn_payload)
    ctx.client.request(
        "POST",
        "/webhooks/whatsapp",
        body=btn_payload,
        headers={"Content-Type": "application/json", "X-Hub-Signature-256": f"sha256={sig}"},
        expected_status=200,
    )
    checks.append("waiver.whatsapp_interactive_button_webhook_accepted")

    return checks
