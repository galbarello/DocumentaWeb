"""Phase 13: Privacy Consent Capture, Retention Policy, PII Crypto-Shredding & Compliance Posture."""
from __future__ import annotations

import uuid
from client import E2EContext

PHASE_TITLE = "Privacy Consent, Retention Policy, PII Crypto-Shredding & Compliance Posture"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []
    admin_tok = ctx.token_for("admin")
    subject_id = f"worker-{uuid.uuid4().hex[:6]}"

    # 1. Record explicit privacy consent
    consent = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/compliance/consent",
        {"subjectScope": 0, "subjectId": subject_id, "noticeVersion": "2026-12", "channel": "web-invite"},
        token=admin_tok,
    )
    assert consent.get("subjectId") == subject_id and consent.get("noticeVersion") == "2026-12", f"Unexpected consent: {consent}"
    checks.append("compliance.privacy_consent_recorded")

    # 2. Update retention policy
    ret = ctx.client.json(
        "PUT",
        f"/api/v1/tenants/{ctx.tenant_id}/compliance/retention-policy",
        {"defaultEvidenceRetentionDays": 1825, "inactiveWorkerAutoShredDays": 3650},
        token=admin_tok,
    )
    assert ret.get("defaultEvidenceRetentionDays") == 1825, f"Unexpected retention: {ret}"
    checks.append("compliance.retention_policy_updated")

    # 3. Crypto-shred subject PII & verify event chain remains valid in compliance posture
    erase = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/compliance/subjects/{subject_id}/erase",
        {"reason": "e2e-lgpd-erasure"},
        token=admin_tok,
    )
    assert erase.get("status") == "[REDACTED-ERASURE]", f"Unexpected erasure response: {erase}"

    posture = ctx.client.json(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/compliance/posture",
        token=admin_tok,
    )
    assert posture.get("eventChainValid") is True, f"Event chain broken after erasure: {posture}"
    assert posture.get("consentRecordsCount", 0) >= 1, f"Missing consent count in posture: {posture}"
    checks.append("compliance.crypto_shred_and_posture_verified")

    return checks
