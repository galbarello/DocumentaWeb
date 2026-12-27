"""Phase 14: Contractor Behavior KPIs, Sandboxed Pivot Grid & Saved Reports."""
from __future__ import annotations

import uuid
from client import E2EContext

PHASE_TITLE = "Contractor Behavior KPIs, Sandboxed Pivot Grid & Saved Reports"


def run(ctx: E2EContext) -> list[str]:
    checks: list[str] = []
    admin_tok = ctx.token_for("admin")

    # 1. Host contractor behavior KPIs & scorecard
    report = ctx.client.json(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/reports/contractor-behavior?days=30",
        token=admin_tok,
    )
    assert "summary" in report and "fleetReadinessPct" in report["summary"], f"Unexpected report: {report}"
    checks.append("reports.contractor_behavior_kpis")

    # 2. Server-side sandboxed pivot query
    pivot = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/reports/pivot",
        {
            "dataset": 0,
            "rows": ["ContractorOrg"],
            "columns": ["Status"],
            "measure": 0,
            "measureField": "Count",
            "windowDays": 30,
        },
        token=admin_tok,
    )
    assert "cells" in pivot and "grandTotal" in pivot, f"Unexpected pivot: {pivot}"
    checks.append("reports.sandboxed_pivot_query")

    # 3. Saved reports presets + custom save + delete
    report_name = f"E2E Pivot {uuid.uuid4().hex[:6]}"
    saved = ctx.client.json(
        "POST",
        f"/api/v1/tenants/{ctx.tenant_id}/reports/saved",
        {
            "name": report_name,
            "dataset": 0,
            "rows": ["RuleCode"],
            "columns": ["Status"],
            "measure": 0,
            "measureField": "Count",
            "windowDays": 30,
            "isSharedWithinScope": True,
        },
        token=admin_tok,
    )
    saved_id = saved["id"]
    listed = ctx.client.json(
        "GET",
        f"/api/v1/tenants/{ctx.tenant_id}/reports/saved",
        token=admin_tok,
    )
    assert any(r.get("id") == saved_id for r in listed), f"Saved report missing from list: {listed}"

    del_res = ctx.client.request(
        "DELETE",
        f"/api/v1/tenants/{ctx.tenant_id}/reports/saved/{saved_id}",
        token=admin_tok,
    )
    assert del_res.status in (200, 204), f"Unexpected delete status: {del_res.status}"
    checks.append("reports.saved_presets_and_crud")

    return checks
