"""Phase 08: P1 Security Hardening — Tenant Privacy Policy (Sensitive PII Link-Only) & Evidence Scan Gate."""
from __future__ import annotations

import json
from client import E2EContext

PHASE_TITLE = "P1 Security Hardening — Sensitive PII Link-Only Policy & Evidence Scan Gate"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []
    admin_tok = ctx.token_for("admin")
    bob_tok = ctx.token_for("bob")

    # 1. Fetch default tenant privacy policy
    initial = ctx.client.json(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/privacy-policy",
        token=admin_tok,
    )
    assert initial.get("whatsAppLinkOnlyForSensitivePii") is False
    patterns = [p.upper() for p in initial.get("sensitiveRulePatterns", [])]
    assert "EMO" in patterns and "F931" in patterns, f"Missing default PII patterns: {patterns}"
    checks.append("security.default_privacy_policy_loaded")

    # 2. Non-HostAdmin (bob) cannot mutate privacy policy
    bob_resp = ctx.client.request(
        "PUT",
        f"/api/v1/tenants/{ctx.tenant_id}/privacy-policy",
        body=json.dumps({"whatsAppLinkOnlyForSensitivePii": True, "blockAllWhatsAppMedia": False}).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        token=bob_tok,
    )
    assert bob_resp.status in (400, 403), f"Expected non-HostAdmin privacy update forbidden, got {bob_resp.status}"
    checks.append("security.privacy_policy_hostadmin_only")

    # 3. HostAdmin enables Sensitive PII Link-Only mode -> persists in MongoDB
    updated = ctx.client.json(
        "PUT",
        f"/api/v1/tenants/{ctx.tenant_id}/privacy-policy",
        {
            "whatsAppLinkOnlyForSensitivePii": True,
            "blockAllWhatsAppMedia": False,
            "sensitiveRulePatterns": ["EMO", "F931", "F30-1", "PAYROLL"],
        },
        token=admin_tok,
    )
    assert updated.get("whatsAppLinkOnlyForSensitivePii") is True

    reloaded = ctx.client.json(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/privacy-policy",
        token=admin_tok,
    )
    assert reloaded.get("whatsAppLinkOnlyForSensitivePii") is True
    assert "EMO" in reloaded.get("sensitiveRulePatterns", [])
    checks.append("security.pii_link_only_policy_persisted")

    # Restore default policy so tenant remains clean for any subsequent runs
    ctx.client.json(
        "PUT",
        f"/api/v1/tenants/{ctx.tenant_id}/privacy-policy",
        {"whatsAppLinkOnlyForSensitivePii": False, "blockAllWhatsAppMedia": False},
        token=admin_tok,
    )

    # 4. Clean evidence upload passes IMalwareScanner gate on REST upload endpoint
    pdf_bytes = (ctx.fixtures_dir / "ar_art_valid.pdf").read_bytes()
    ev = ctx.client.upload_evidence(ctx.tenant_id, "clean-p1-evidence.pdf", "application/pdf", pdf_bytes, admin_tok)
    assert ev.get("storageKey"), f"Expected stored evidence key: {ev}"
    checks.append("security.portal_evidence_malware_scan_gate")

    return checks
