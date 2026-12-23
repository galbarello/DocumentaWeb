"""Phase 12: LATAM Phase L3 — Mexico, Colombia & Peru statutory analyzers, registries & SAP/TOTVS AP exports."""
from __future__ import annotations

import datetime as dt
import uuid
from client import E2EContext

PHASE_TITLE = "LATAM Phase L3 (Mexico, Colombia & Peru Statutory Packs, Registries & SAP/TOTVS Exports)"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []
    admin_tok = ctx.token_for("admin")
    suffix = uuid.uuid4().hex[:6]
    period = dt.datetime.now(dt.timezone.utc).strftime("%Y-%m")

    # 1. Wave 2 Tax-ID validation (MX RFC, CO NIT, PE RUC)
    for cc, valid_val in [("MX", "ABC200101AB1"), ("CO", "900.123.456-8"), ("PE", "20100047218")]:
        res = ctx.client.json("POST", "/api/v1/latam/validate-tax-id", {"countryCode": cc, "value": valid_val}, token=admin_tok)
        assert res.get("isValid") is True, f"Valid {cc} tax ID rejected: {res}"
    checks.append("latam_l3.wave2_tax_ids_validated")

    # 2. Wave 2 Government Registry Lookups (SAT, DIAN, SUNAT)
    for cc, tax_id, expected_reg in [("MX", "ABC200101AB1", "SAT"), ("CO", "900.123.456-8", "DIAN"), ("PE", "20100047218", "SUNAT")]:
        reg = ctx.client.json("POST", "/api/v1/latam/registry/lookup", {"countryCode": cc, "taxId": tax_id}, token=admin_tok)
        assert reg.get("found") is True and reg.get("registry") == expected_reg, f"Unexpected {cc} registry response: {reg}"
    checks.append("latam_l3.sat_dian_sunat_registries")

    # 3. Statutory clause verification for MX (32-D), CO (PILA), PE (EMO)
    mx_clause = ctx.client.json(
        "POST",
        "/api/v1/latam/verify-clause",
        {
            "countryCode": "MX",
            "text": f"Opinión de Cumplimiento 32-D SAT en sentido positivo. RFC ABC200101AB1. Periodo: {period}.",
            "hostTaxId": "ABC200101AB1",
            "expectedPeriod": period,
            "ruleCode": "MX-SAT-32D",
        },
        token=admin_tok,
    )
    assert mx_clause.get("isClean") is True and mx_clause.get("documentType") == "SAT-32D", f"MX 32-D failed: {mx_clause}"

    co_clause = ctx.client.json(
        "POST",
        "/api/v1/latam/verify-clause",
        {
            "countryCode": "CO",
            "text": f"Planilla PILA pagada y liquidada. NIT 900.123.456-8. Periodo: {period}.",
            "hostTaxId": "900.123.456-8",
            "expectedPeriod": period,
            "ruleCode": "CO-PILA-MENSUAL",
        },
        token=admin_tok,
    )
    assert co_clause.get("isClean") is True and co_clause.get("documentType") == "PILA", f"CO PILA failed: {co_clause}"

    pe_clause = ctx.client.json(
        "POST",
        "/api/v1/latam/verify-clause",
        {
            "countryCode": "PE",
            "text": "Examen Médico Ocupacional (EMO) Resultado: APTO sin restricciones. RUC 20100047218.",
            "hostTaxId": "20100047218",
            "ruleCode": "PE-EMO-VIGENTE",
        },
        token=admin_tok,
    )
    assert pe_clause.get("isClean") is True and pe_clause.get("documentType") == "EMO", f"PE EMO failed: {pe_clause}"
    checks.append("latam_l3.statutory_clauses_mx_co_pe")

    # 4. Provision MX country pack + contractor org + verify SAP & TOTVS CSV & JSON AP exports
    ctx.client.json("POST", f"/api/v1/tenants/{ctx.tenant_id}/country-packs/MX/provision", {}, token=admin_tok)
    org_id = f"e2e-mx-ap-{suffix}"
    now = dt.datetime.now(dt.timezone.utc)
    ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/contractors",
        {
            "contractorOrgId": org_id,
            "name": f"E2E Monterrey {suffix} S.A. de C.V.",
            "taxId": "ABC200101AB1",
            "isIndependent": False,
            "allowedSiteIds": ["plant-north"],
            "contractStartUtc": (now - dt.timedelta(days=10)).isoformat(),
            "contractEndUtc": (now + dt.timedelta(days=300)).isoformat(),
        },
        token=admin_tok,
    )

    sap_csv = ctx.client.request(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/exports/ap-clearance.csv?template=sap&period={period}",
        token=admin_tok,
        expected_status=200,
    )
    assert "LIFNR,NAME1,STCD1,GJAHR_MONAT,CLEARANCE_STATUS,ZLSPR" in sap_csv.text, f"Missing SAP header: {sap_csv.text[:200]}"

    totvs_csv = ctx.client.request(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/exports/ap-clearance.csv?template=totvs&period={period}",
        token=admin_tok,
        expected_status=200,
    )
    assert "A2_COD;A2_NOME;A2_CGC;PERIODO;E2_STATLIB;BLOQUEIO" in totvs_csv.text, f"Missing TOTVS header: {totvs_csv.text[:200]}"

    sap_json = ctx.client.json(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/exports/ap-clearance.json?template=sap&period={period}",
        token=admin_tok,
    )
    assert sap_json.get("template") == "sap" and len(sap_json.get("items", [])) >= 1, f"Unexpected SAP JSON export: {sap_json}"
    checks.append("latam_l3.sap_and_totvs_ap_exports")

    return checks
