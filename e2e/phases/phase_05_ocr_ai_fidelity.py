"""
Phase 05: OCR Fidelity & AI Automatic Checks Suite.
Tests the full mounted BYOAI + PdfPig + StatutoryClauseAnalyzer pipeline against the golden
compliance corpus (real binary PDFs + raster PNG certificate scans) and enforces quantitative
accuracy, mismatch-recall, Tier-0 zero-token short-circuit, SHA-256 caching, and four-eyes invariants.
"""
from __future__ import annotations

import datetime as dt
import json
import uuid
from client import E2EContext

PHASE_TITLE = "OCR Fidelity, Statutory Clause Analyzer & AI Automatic Pre-Verification Checks"


def _norm_tax(val: str | None) -> str:
    return "".join(ch for ch in (val or "").upper() if ch.isalnum())


def _norm_date(val: str | None) -> str:
    return (val or "")[:10]


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []
    admin_tok = ctx.token_for("admin")
    suffix = uuid.uuid4().hex[:6]

    # Reset mock-ai audit log when running in deterministic mock mode
    if ctx.ai_mode == "mock" and ctx.mock_ai_url:
        ctx.client.json("POST", f"{ctx.mock_ai_url}/_e2e/reset", {}, expected_status=200)

    # 1. Configure tenant BYOAI provider (encrypted at rest in MongoDB)
    provider_enum = {
        "Local": 0,
        "Ollama": 1,
        "OpenAiCompatible": 2,
        "AzureOpenAi": 3,
        "Gemini": 4,
        "Anthropic": 5,
    }.get(ctx.ai_provider, 1)

    cfg_payload = {
        "provider": provider_enum,
        "endpoint": ctx.ai_endpoint_internal if ctx.ai_provider in ("Ollama", "OpenAiCompatible", "AzureOpenAi") else None,
        "model": ctx.ai_model,
        "apiKey": ctx.ai_api_key or "e2e-mock-secret-key-9999",
        "timeoutSeconds": 45,
        "allowVision": True,
        "customInstructions": "Extract exact policyNumber, taxId (CUIT/RUT), and ISO expiresAt date.",
        "monthlyTokenBudget": 500000,
    }
    saved_cfg = ctx.client.json("PUT", f"/api/v1/tenants/{ctx.tenant_id}/ai/config", cfg_payload, token=admin_tok)
    assert saved_cfg.get("allowVision") is True
    checks.append("ai.tenant_byoai_config_persisted")

    # 2. Provision contractor + worker for OCR/AI fidelity uploads
    org_id = f"e2e-ocr-org-{suffix}"
    now = dt.datetime.now(dt.timezone.utc)
    ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/contractors",
        {
            "contractorOrgId": org_id,
            "name": f"E2E OCR Fidelity {suffix} S.A.",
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
            "fullName": f"Ana OCR {suffix}",
            "documentNumber": f"DNI-OCR-{suffix}",
            "assignedProfileCodes": [],
            "photoStorageKey": None,
        },
        token=admin_tok,
    )
    worker_id = worker["id"]

    # 3. Execute every golden fixture through upload -> SubmitCredential -> PreVerify
    manifest = json.loads((ctx.fixtures_dir / "ground-truth.json").read_text(encoding="utf-8"))

    policy_matches = policy_total = 0
    tax_matches = tax_total = 0
    expiry_matches = expiry_total = 0
    mismatch_detected = mismatch_expected = 0
    tier_zero_hits = tier_zero_expected = 0
    auto_approval_violations = 0
    valid_png_cred_id = None

    # Provision Chilean tenant BYOAI + contractor org for CL-F30-1 host RUT verification
    cl_tenant = "acme-chile"
    ctx.client.json("PUT", f"/api/v1/tenants/{cl_tenant}/ai/config", cfg_payload, token=admin_tok)
    cl_org_id = f"e2e-ocr-cl-{suffix}"
    ctx.client.json(
        "POST",
        f"/api/v1/tenants/{cl_tenant}/contractors",
        {
            "contractorOrgId": cl_org_id,
            "name": f"E2E Chile {suffix} SpA",
            "taxId": "76.123.456-0",
            "isIndependent": False,
            "allowedSiteIds": ["mine-atacama"],
            "contractStartUtc": (now - dt.timedelta(days=10)).isoformat(),
            "contractEndUtc": (now + dt.timedelta(days=300)).isoformat(),
        },
        token=admin_tok,
    )

    for case in manifest["cases"]:
        case_tenant = cl_tenant if case["country"] == "CL" else ctx.tenant_id
        case_org = cl_org_id if case["country"] == "CL" else org_id
        file_bytes = (ctx.fixtures_dir / case["fileName"]).read_bytes()
        ev = ctx.client.upload_evidence(case_tenant, case["fileName"], case["contentType"], file_bytes, admin_tok)

        # Scope 0 = ContractorOrg for AR-/CL- statutory docs, Scope 1 = Worker for HEIGHT-INS
        is_org_doc = case["ruleCode"].startswith(("AR-", "CL-"))
        subject_scope = 0 if is_org_doc else 1
        subject_id = case_org if is_org_doc else worker_id

        cred = ctx.client.json(
            "POST",
            f"/api/v1/tenants/{case_tenant}/credentials",
            {
                "contractorOrgId": case_org,
                "subjectScope": subject_scope,
                "subjectId": subject_id,
                "ruleCode": case["ruleCode"],
                "storageKey": ev["storageKey"],
                "sha256Hex": ev["sha256Hex"],
                "fileName": ev["fileName"],
                "contentType": ev["contentType"],
                "policyNumber": case["submittedPolicyNumber"],
                "issuedAtUtc": (now - dt.timedelta(days=5)).isoformat(),
                "expiresAtUtc": f"{case['submittedExpiresAt']}T00:00:00Z",
                "billingPeriod": case.get("billingPeriod"),
            },
            token=admin_tok,
        )
        cred_id = cred["id"]
        if case["id"] == "height_cert_valid_scan":
            valid_png_cred_id = cred_id

        pv = ctx.client.json(
            "POST",
            f"/api/v1/tenants/{case_tenant}/credentials/{cred_id}/preverify",
            {},
            token=admin_tok,
            expected_status=200,
        )

        exp = case["expected"]

        # Field extraction accuracy scoring
        if exp.get("policyNumber"):
            policy_total += 1
            if (pv.get("extractedPolicyNumber") or "").strip().upper() == exp["policyNumber"].upper():
                policy_matches += 1
        if exp.get("taxId"):
            tax_total += 1
            if _norm_tax(pv.get("extractedTaxId")) == _norm_tax(exp["taxId"]):
                tax_matches += 1
        if exp.get("expiresAt"):
            expiry_total += 1
            if _norm_date(pv.get("extractedExpiresAtUtc")) == exp["expiresAt"]:
                expiry_matches += 1

        # Mismatch / statutory failure recall
        mismatches = pv.get("mismatches") or []
        if exp.get("expectMismatch"):
            mismatch_expected += 1
            sub = (exp.get("mismatchSubstring") or "").lower()
            if mismatches and (not sub or any(sub in m.lower() for m in mismatches)):
                mismatch_detected += 1
        else:
            assert not mismatches, f"False-positive mismatch on clean fixture '{case['id']}': {mismatches}"

        # Tier-0 zero-token short-circuit verification on digital PDFs
        if exp.get("expectTierZero"):
            tier_zero_expected += 1
            if pv.get("promptTokens", 0) == 0 and "tier0" in (pv.get("optimizationApplied") or "").lower():
                tier_zero_hits += 1

        # Four-eyes invariant: credential MUST remain Submitted (status == 0 or "Submitted")
        creds_list = ctx.client.json(
            "GET",
            f"/api/v1/tenants/{case_tenant}/credentials?contractorOrgId={case_org}",
            token=admin_tok,
        )
        cur = next((c for c in creds_list if c["id"] == cred_id), None)
        assert cur is not None
        status_val = cur.get("status")
        if status_val not in (0, "Submitted"):
            auto_approval_violations += 1

    # 4. SHA-256 Content Cache verification: re-submit identical PNG bytes -> 0 extra external LLM tokens
    assert valid_png_cred_id is not None
    png_bytes = (ctx.fixtures_dir / "height_cert_valid_scan.png").read_bytes()
    ev_dup = ctx.client.upload_evidence(ctx.tenant_id, "height_cert_valid_scan_dup.png", "image/png", png_bytes, admin_tok)
    dup_cred = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/credentials",
        {
            "contractorOrgId": org_id,
            "subjectScope": 1,
            "subjectId": worker_id,
            "ruleCode": "HEIGHT-INS",
            "storageKey": ev_dup["storageKey"],
            "sha256Hex": ev_dup["sha256Hex"],
            "fileName": ev_dup["fileName"],
            "contentType": ev_dup["contentType"],
            "policyNumber": "HGT-2026-7721",
            "issuedAtUtc": (now - dt.timedelta(days=5)).isoformat(),
            "expiresAtUtc": f"{manifest['cases'][6]['submittedExpiresAt']}T00:00:00Z",
        },
        token=admin_tok,
    )
    pv_cached = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/credentials/{dup_cred['id']}/preverify",
        {},
        token=admin_tok,
    )
    cache_hit = (
        pv_cached.get("promptTokens", 0) == 0
        and "cache" in (pv_cached.get("optimizationApplied") or "").lower()
    )
    checks.append("ai.sha256_content_cache_hit")

    # 5. Inspect mock-ai HTTP request log (strict vision + compacted-text + token-cap contract)
    if ctx.ai_mode == "mock" and ctx.mock_ai_url:
        req_log = ctx.client.json("GET", f"{ctx.mock_ai_url}/_e2e/requests", expected_status=200)
        vision_calls = [r for r in req_log["requests"] if r["hasImage"]]
        text_calls = [r for r in req_log["requests"] if not r["hasImage"]]
        # 2 unique PNG scans -> vision (hasImage=True); 2 CL PDFs -> compacted text; 4 AR PDFs = Tier-0; 1 dup PNG = cache
        assert len(vision_calls) == 2, f"Expected 2 vision calls for unique PNG scans, saw {len(vision_calls)}: {req_log}"
        assert len(text_calls) == 2, f"Expected 2 compacted-text calls for CL PDFs, saw {len(text_calls)}: {req_log}"
        for entry in req_log["requests"]:
            assert 0 < entry["maxTokens"] <= 256, f"Output token cap violated: {entry['maxTokens']}"
            assert entry["userTextChars"] <= 3600, f"Text compaction limit exceeded: {entry['userTextChars']}"
        checks.append("ai.vision_payload_and_token_cap_contract")

    # 6. Verify /ai/usage telemetry reflects short-circuits & cache hits across both tenants
    usage = ctx.client.json("GET", f"/api/v1/tenants/{ctx.tenant_id}/ai/usage", token=admin_tok)
    cl_usage = ctx.client.json("GET", f"/api/v1/tenants/{cl_tenant}/ai/usage", token=admin_tok)
    total_tier0 = usage.get("tierZeroShortCircuits", 0) + cl_usage.get("tierZeroShortCircuits", 0)
    assert total_tier0 >= tier_zero_expected, f"Expected Tier-0 telemetry >= {tier_zero_expected}: ar={usage}, cl={cl_usage}"
    assert usage.get("sha256CacheHits", 0) >= 1, f"Expected SHA-256 cache telemetry: {usage}"
    checks.append("ai.token_usage_telemetry")

    # Quantitative Fidelity Gate
    policy_min = 1.0 if ctx.ai_mode == "mock" else 0.90
    tax_min = 1.0 if ctx.ai_mode == "mock" else 0.95
    expiry_min = 1.0 if ctx.ai_mode == "mock" else 0.95

    policy_rate = policy_matches / max(1, policy_total)
    tax_rate = tax_matches / max(1, tax_total)
    expiry_rate = expiry_matches / max(1, expiry_total)
    mismatch_recall = mismatch_detected / max(1, mismatch_expected)
    tier_zero_rate = tier_zero_hits / max(1, tier_zero_expected)

    ctx.metrics["ocrAiFidelity"] = {
        "policyMatches": policy_matches,
        "policyTotal": policy_total,
        "policyMatchRate": round(policy_rate, 4),
        "policyMinRate": policy_min,
        "taxIdMatches": tax_matches,
        "taxIdTotal": tax_total,
        "taxIdMatchRate": round(tax_rate, 4),
        "taxIdMinRate": tax_min,
        "expiryMatches": expiry_matches,
        "expiryTotal": expiry_total,
        "expiryMatchRate": round(expiry_rate, 4),
        "expiryMinRate": expiry_min,
        "mismatchDetected": mismatch_detected,
        "mismatchExpected": mismatch_expected,
        "mismatchRecall": round(mismatch_recall, 4),
        "tierZeroHits": tier_zero_hits,
        "tierZeroExpected": tier_zero_expected,
        "tierZeroRate": round(tier_zero_rate, 4),
        "cacheHit": cache_hit,
        "autoApprovalViolations": auto_approval_violations,
    }

    assert policy_rate >= policy_min, f"Policy OCR fidelity {policy_rate:.2%} < {policy_min:.0%}"
    assert tax_rate >= tax_min, f"Tax ID OCR fidelity {tax_rate:.2%} < {tax_min:.0%}"
    assert expiry_rate >= expiry_min, f"Expiry OCR fidelity {expiry_rate:.2%} < {expiry_min:.0%}"
    assert mismatch_recall == 1.0, f"Safety-critical mismatch recall {mismatch_recall:.2%} != 100%"
    assert tier_zero_rate == 1.0, f"Tier-0 digital PDF short-circuit rate {tier_zero_rate:.2%} != 100%"
    assert cache_hit is True, "SHA-256 content cache did not trigger on duplicate upload"
    assert auto_approval_violations == 0, f"Four-eyes invariant violated {auto_approval_violations} time(s)"
    checks.append("ai.quantitative_ocr_fidelity_gate")

    return checks
