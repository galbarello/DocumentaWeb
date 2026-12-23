"""Phase 10: Wave 1 Deal-Closer Pack — Tango/Softland AP CSVs & 1-Click Legal Audit Pack."""
from __future__ import annotations

import io
import json
import uuid
import zipfile
from client import E2EContext

PHASE_TITLE = "Wave 1 Deal-Closer Pack — Tango/Softland AP Exports & Legal Audit Pack"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []
    admin_tok = ctx.token_for("admin")
    suffix = uuid.uuid4().hex[:6]

    # Ensure tenant has Growth entitlements
    ctx.client.json(
        "PUT",
        f"/api/v1/tenants/{ctx.tenant_id}/entitlements",
        {"planSku": "growth", "addOnSkus": []},
        token=admin_tok,
    )

    # 1. Tango Gestión semicolon CSV AP-hold export
    tango = ctx.client.request(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/exports/ap-clearance.csv?template=tango",
        token=admin_tok,
        expected_status=200,
    )
    assert "COD_PROVEE;RAZON_SOC;CUIT;PERIODO;ESTADO_PAGO;BLOQUEADO" in tango.text, f"Bad Tango header: {tango.text[:120]}"
    checks.append("wave1.tango_ap_clearance_csv")

    # 2. Softland comma CSV AP-hold export
    softland = ctx.client.request(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/exports/ap-clearance.csv?template=softland",
        token=admin_tok,
        expected_status=200,
    )
    assert "CodAux,NomAux,RutAux,Periodo,EstadoPago,Retenido" in softland.text, f"Bad Softland header: {softland.text[:120]}"
    checks.append("wave1.softland_ap_clearance_csv")

    # 3. 1-Click Legal Audit Pack (.zip with cover sheet, waiver history, clearance history & manifest.sha256)
    pack = ctx.client.request(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/exports/legal-audit-pack.zip",
        token=admin_tok,
        expected_status=200,
    )
    with zipfile.ZipFile(io.BytesIO(pack.body_bytes)) as zf:
        names = set(zf.namelist())
        for required in ("LEGAL_DEFENSE_COVER.md", "waiver-escalations.json", "payment-clearance-history.json", "manifest.sha256"):
            assert required in names, f"Missing {required} in legal-audit-pack.zip: {names}"
        cover = zf.read("LEGAL_DEFENSE_COVER.md").decode("utf-8")
        assert "Art. 30 LCT" in cover and "VERIFIED (INTACT)" in cover, f"Unexpected legal cover: {cover[:200]}"
    checks.append("wave1.legal_audit_pack_zip")

    # 4. Entitlement gating check: Starter tenant without add-on is blocked from legal-audit-pack.zip
    starter_tenant = f"e2e-w1-st-{suffix}"
    ctx.client.json(
        "PUT",
        f"/api/v1/tenants/{starter_tenant}/entitlements",
        {"planSku": "starter", "addOnSkus": []},
        token=admin_tok,
    )
    blocked = ctx.client.request(
        "GET",
        f"/api/v1/tenants/{starter_tenant}/exports/legal-audit-pack.zip",
        token=admin_tok,
    )
    assert blocked.status == 400, f"Expected Starter legal-audit-pack gated (400), got {blocked.status}"
    checks.append("wave1.entitlement_gating_verified")

    return checks
