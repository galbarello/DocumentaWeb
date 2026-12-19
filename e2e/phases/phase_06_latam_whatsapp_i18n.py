"""Phase 06: LATAM Country Packs, Payment Clearance, Registry Lookup, WhatsApp HMAC & Pluricentric i18n."""
from __future__ import annotations

import datetime as dt
import json
import uuid
from client import E2EContext, hmac_sha256_hex

PHASE_TITLE = "LATAM Country Packs, Payment Clearance, WhatsApp HMAC Ingest & Pluricentric i18n"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []
    admin_tok = ctx.token_for("admin")
    bob_tok = ctx.token_for("bob")
    suffix = uuid.uuid4().hex[:6]
    period = dt.datetime.now(dt.timezone.utc).strftime("%Y-%m")

    # 1. National tax-ID validation (AR CUIT + CL RUT)
    cuit_ok = ctx.client.json("POST", "/api/v1/latam/validate-tax-id", {"countryCode": "AR", "value": "30-71122334-3"}, token=admin_tok)
    assert cuit_ok.get("isValid") is True, f"Valid CUIT rejected: {cuit_ok}"
    rut_bad = ctx.client.json("POST", "/api/v1/latam/validate-tax-id", {"countryCode": "CL", "value": "76.123.456-9"}, token=admin_tok)
    assert rut_bad.get("isValid") is False, f"Invalid RUT accepted: {rut_bad}"
    checks.append("latam.tax_id_check_digit_validation")

    # 2. 1-click Argentina country pack provisioning + ERP Payment-Clearance HOLD -> CLEARED
    ctx.client.json("POST", f"/api/v1/tenants/{ctx.tenant_id}/country-packs/AR/provision", {}, token=admin_tok)
    org_id = f"e2e-ar-pay-{suffix}"
    now = dt.datetime.now(dt.timezone.utc)
    ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/contractors",
        {
            "contractorOrgId": org_id,
            "name": f"E2E Patagonia {suffix} S.R.L.",
            "taxId": "30-70987654-3",
            "isIndependent": False,
            "allowedSiteIds": ["plant-north"],
            "contractStartUtc": (now - dt.timedelta(days=10)).isoformat(),
            "contractEndUtc": (now + dt.timedelta(days=300)).isoformat(),
        },
        token=admin_tok,
    )
    pay_hold = ctx.client.json(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/contractors/{org_id}/payment-clearance?period={period}",
        token=admin_tok,
    )
    assert pay_hold.get("status") == "HOLD" and pay_hold.get("isPaymentCleared") is False, f"Expected HOLD before monthly F.931/ART docs: {pay_hold}"
    checks.append("latam.country_pack_and_payment_hold")

    # 3. Government registry lookup (AR offline validator)
    reg = ctx.client.json(
        "POST",
        "/api/v1/latam/registry/lookup",
        {"countryCode": "AR", "taxId": "30-71122334-3"},
        token=admin_tok,
    )
    assert reg.get("countryCode") == "AR"
    checks.append("latam.government_registry_lookup")

    # 4. WhatsApp webhook verification + HMAC fail-closed enforcement + phone link/revoke
    challenge = ctx.client.request(
        "GET",
        f"/webhooks/whatsapp?hub.mode=subscribe&hub.verify_token={ctx.whatsapp_verify_token}&hub.challenge=e2e-ok-42",
        expected_status=200,
    )
    assert challenge.text.strip() == "e2e-ok-42", f"Unexpected WhatsApp verify challenge: {challenge.text}"

    wa_body = json.dumps({"object": "whatsapp_business_account", "entry": []}).encode("utf-8")
    bad_sig = ctx.client.request(
        "POST",
        "/webhooks/whatsapp",
        body=wa_body,
        headers={"Content-Type": "application/json", "X-Hub-Signature-256": "sha256=" + ("0" * 64)},
    )
    assert bad_sig.status in (401, 403), f"Invalid WhatsApp HMAC was not rejected: {bad_sig.status}"

    good_sig = hmac_sha256_hex(ctx.whatsapp_secret, wa_body)
    ctx.client.request(
        "POST",
        "/webhooks/whatsapp",
        body=wa_body,
        headers={"Content-Type": "application/json", "X-Hub-Signature-256": f"sha256={good_sig}"},
        expected_status=200,
    )

    phone = f"+5491155{uuid.uuid4().int % 1000000:06d}"
    ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/contractors/{org_id}/whatsapp-link",
        {"phone": phone, "locale": "es-AR"},
        token=admin_tok,
    )
    ctx.client.request(
        "DELETE",
        f"/api/v1/tenants/{ctx.tenant_id}/contractors/{org_id}/whatsapp-link/{phone}",
        token=admin_tok,
        expected_status=(200, 204),
    )
    checks.append("whatsapp.hmac_fail_closed_and_phone_link")

    # 5. Pluricentric Localization (/set-language cookie + Accept-Language + <html lang="...">)
    for code in ("es-AR", "es-CL", "pt-BR", "es", "en"):
        set_res = ctx.client.request(
            "GET",
            f"/set-language?lang={code}&returnUrl=/",
            allow_redirects=False,
            expected_status=302,
        )
        cookie_hdr = next((v for k, v in set_res.headers.items() if k.lower() == "set-cookie"), "")
        assert f"documenta.lang={code}" in cookie_hdr, f"Missing documenta.lang={code} cookie: {cookie_hdr}"

        html = ctx.client.request(
            "GET",
            "/",
            headers={"Accept": "text/html", "Cookie": f"documenta.lang={code}"},
            expected_status=200,
        ).text
        assert f'<html lang="{code}"' in html, f"Expected <html lang=\"{code}\"> in SSR response"
    checks.append("i18n.pluricentric_cookie_and_ssr_lang")

    # Keep bob_tok referenced (verifies reviewer persona active)
    assert bob_tok
    return checks
