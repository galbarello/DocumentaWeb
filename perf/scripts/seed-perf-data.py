#!/usr/bin/env python3
"""
Deterministic high-cardinality data seeder for DocumentaWeb performance & stress tests.
Seeds realistic multi-org, multi-site GatePass entities and pre-issues ES256 signed QR tokens
so k6 stress scenarios exercise real MongoDB indexes, clearance evaluation, and event chains.
"""
from __future__ import annotations

import argparse
import concurrent.futures
import datetime as dt
import json
import os
import sys
import time
import urllib.error
import urllib.request
import uuid


def http_json(method: str, url: str, body=None, token: str | None = None, timeout: int = 30):
    data = None if body is None else json.dumps(body).encode("utf-8")
    headers = {"Accept": "application/json"}
    if data is not None:
        headers["Content-Type"] = "application/json"
    if token:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            raw = resp.read().decode("utf-8")
            return resp.status, (json.loads(raw) if raw else None)
    except urllib.error.HTTPError as e:
        err_body = e.read().decode("utf-8", errors="replace")
        raise RuntimeError(f"HTTP {e.code} {method} {url}: {err_body}") from e


def login(base_url: str, username: str, password: str = "documenta") -> dict:
    _, data = http_json("POST", f"{base_url}/api/v1/auth/token", {"username": username, "password": password})
    return data


def submit_and_approve(base_url: str, tenant: str, submitter_token: str, reviewer_token: str, payload: dict):
    _, created = http_json("POST", f"{base_url}/api/v1/tenants/{tenant}/credentials", payload, submitter_token)
    cred_id = created["id"]
    http_json(
        "POST",
        f"{base_url}/api/v1/tenants/{tenant}/credentials/{cred_id}/approve",
        {"verifiedExpiresAtUtc": payload.get("expiresAtUtc"), "notes": "Perf seed verified"},
        reviewer_token,
    )
    return cred_id


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--base-url", default="http://127.0.0.1:8080")
    parser.add_argument("--output", default="perf/results/fixture.json")
    parser.add_argument("--orgs", type=int, default=12)
    parser.add_argument("--workers-per-org", type=int, default=10)
    parser.add_argument("--equipment-per-org", type=int, default=3)
    parser.add_argument("--initial-scans", type=int, default=360)
    parser.add_argument("--threads", type=int, default=8)
    args = parser.parse_args()

    t0 = time.monotonic()
    base = args.base_url.rstrip("/")
    tenant = "acme-plant"
    sites = ["plant-north", "plant-south", "plant-west"]
    gates = ["gate-1", "gate-2", "gate-3", "gate-4"]

    print(f"[seed] Authenticating personas against {base} ...")
    admin_pair = login(base, "admin")
    alice_pair = login(base, "alice")
    bob_pair = login(base, "bob")
    gate_pair = login(base, "gate1")
    carol_pair = login(base, "carol")

    admin_tok = admin_pair["accessToken"]
    alice_tok = alice_pair["accessToken"]
    bob_tok = bob_pair["accessToken"]

    now = dt.datetime.now(dt.timezone.utc)
    issued = (now - dt.timedelta(days=15)).isoformat()
    expires_far = (now + dt.timedelta(days=180)).isoformat()
    expires_soon = (now + dt.timedelta(days=14)).isoformat()
    contract_start = (now - dt.timedelta(days=30)).isoformat()
    contract_end = (now + dt.timedelta(days=335)).isoformat()

    # 1. Create Contractor Organizations + Org-level GL Insurance
    org_ids = [f"perf-org-{i:02d}" for i in range(1, args.orgs + 1)]
    print(f"[seed] Registering {len(org_ids)} contractor organizations ...")

    def seed_org(org_id: str):
        http_json(
            "POST",
            f"{base}/api/v1/tenants/{tenant}/contractors",
            {
                "contractorOrgId": org_id,
                "name": f"Perf Contractor {org_id.upper()} LLC",
                "taxId": f"TAX-99-{org_id}",
                "isIndependent": False,
                "allowedSiteIds": sites,
                "contractStartUtc": contract_start,
                "contractEndUtc": contract_end,
            },
            admin_tok,
        )
        submit_and_approve(
            base,
            tenant,
            alice_tok,
            bob_tok,
            {
                "contractorOrgId": org_id,
                "subjectScope": 0,  # ContractorOrg
                "subjectId": org_id,
                "ruleCode": "GEN-LIABILITY-INS",
                "storageKey": f"tenants/{tenant}/evidence/perf/{org_id}-gl.pdf",
                "sha256Hex": "a" * 64,
                "fileName": f"{org_id}-gl.pdf",
                "contentType": "application/pdf",
                "policyNumber": f"GL-{org_id}",
                "issuedAtUtc": issued,
                "expiresAtUtc": expires_far,
            },
        )

    with concurrent.futures.ThreadPoolExecutor(max_workers=args.threads) as pool:
        list(pool.map(seed_org, org_ids))

    # 2. Register Workers + Credentials + Issue Signed QR Tokens
    worker_jobs = [
        (org_id, idx)
        for org_id in org_ids
        for idx in range(1, args.workers_per_org + 1)
    ]
    print(f"[seed] Registering {len(worker_jobs)} workers, credentials & ES256 QR badges ...")

    def seed_worker(job):
        org_id, idx = job
        use_height = (idx % 2 == 0)
        profiles = ["base-entry", "work-at-height"] if use_height else ["base-entry"]
        _, w = http_json(
            "POST",
            f"{base}/api/v1/tenants/{tenant}/workers",
            {
                "contractorOrgId": org_id,
                "fullName": f"Worker {org_id}-{idx:02d}",
                "documentNumber": f"DOC-{org_id}-{idx:03d}",
                "assignedProfileCodes": profiles,
                "photoStorageKey": None,
            },
            admin_tok,
        )
        wid = w["id"]
        submit_and_approve(
            base,
            tenant,
            alice_tok,
            bob_tok,
            {
                "contractorOrgId": org_id,
                "subjectScope": 1,  # Worker
                "subjectId": wid,
                "ruleCode": "GOV-ID-CHECK",
                "storageKey": f"tenants/{tenant}/evidence/perf/{wid}-id.pdf",
                "sha256Hex": "b" * 64,
                "fileName": f"{wid}-id.pdf",
                "contentType": "application/pdf",
                "policyNumber": f"ID-{idx:04d}",
                "issuedAtUtc": issued,
                "expiresAtUtc": None,
            },
        )
        if use_height:
            for rule_code, exp in [("WORK-AT-HEIGHT-INS", expires_soon if idx % 5 == 0 else expires_far), ("HEIGHT-TRAINING-CERT", expires_far)]:
                submit_and_approve(
                    base,
                    tenant,
                    alice_tok,
                    bob_tok,
                    {
                        "contractorOrgId": org_id,
                        "subjectScope": 1,
                        "subjectId": wid,
                        "ruleCode": rule_code,
                        "storageKey": f"tenants/{tenant}/evidence/perf/{wid}-{rule_code}.pdf",
                        "sha256Hex": "c" * 64,
                        "fileName": f"{wid}-{rule_code}.pdf",
                        "contentType": "application/pdf",
                        "policyNumber": f"{rule_code}-{idx:03d}",
                        "issuedAtUtc": issued,
                        "expiresAtUtc": exp,
                    },
                )

        _, qr = http_json("GET", f"{base}/api/v1/tenants/{tenant}/workers/{wid}/qr?siteId={sites[0]}", token=admin_tok)
        return wid, {"scope": "worker", "subjectId": wid, "orgId": org_id, "token": qr["token"]}

    worker_ids = []
    qr_tokens = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=args.threads) as pool:
        for wid, qr_entry in pool.map(seed_worker, worker_jobs):
            worker_ids.append(wid)
            qr_tokens.append(qr_entry)

    # 3. Register Equipment Assets + Credentials + Issue Signed QR Tokens
    equip_jobs = [
        (org_id, idx)
        for org_id in org_ids
        for idx in range(1, args.equipment_per_org + 1)
    ]
    print(f"[seed] Registering {len(equip_jobs)} equipment assets, credentials & ES256 QR badges ...")

    def seed_equipment(job):
        org_id, idx = job
        _, eq = http_json(
            "POST",
            f"{base}/api/v1/tenants/{tenant}/equipment",
            {
                "contractorOrgId": org_id,
                "assetCategory": "Automated Ladder",
                "serialNumber": f"SN-{org_id}-{idx:03d}",
                "label": f"Ladder {org_id[-2:]}-#{idx:02d}",
                "assignedProfileCodes": ["automated-ladder"],
            },
            admin_tok,
        )
        eid = eq["id"]
        for rule_code in ("LADDER-OPS-CERT", "ANNUAL-LOAD-TEST"):
            submit_and_approve(
                base,
                tenant,
                alice_tok,
                bob_tok,
                {
                    "contractorOrgId": org_id,
                    "subjectScope": 2,  # Equipment
                    "subjectId": eid,
                    "ruleCode": rule_code,
                    "storageKey": f"tenants/{tenant}/evidence/perf/{eid}-{rule_code}.pdf",
                    "sha256Hex": "d" * 64,
                    "fileName": f"{eid}-{rule_code}.pdf",
                    "contentType": "application/pdf",
                    "policyNumber": f"{rule_code}-{idx:03d}",
                    "issuedAtUtc": issued,
                    "expiresAtUtc": expires_far,
                },
            )
        _, qr = http_json("GET", f"{base}/api/v1/tenants/{tenant}/equipment/{eid}/qr?siteId={sites[0]}", token=admin_tok)
        return eid, {"scope": "equipment", "subjectId": eid, "orgId": org_id, "token": qr["token"]}

    equipment_ids = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=args.threads) as pool:
        for eid, qr_entry in pool.map(seed_equipment, equip_jobs):
            equipment_ids.append(eid)
            qr_tokens.append(qr_entry)

    # 4. Seed realistic historical gate scans across sites so O(N) stream history & muster are populated
    print(f"[seed] Seeding {args.initial_scans} historical gate scans across {len(sites)} sites ...")
    per_site = max(1, args.initial_scans // len(sites))

    def seed_site_scans(site_idx: int):
        site = sites[site_idx]
        count = 0
        for i in range(per_site):
            qr = qr_tokens[(site_idx * per_site + i) % len(qr_tokens)]
            gate = gates[i % len(gates)]
            direction = 0 if (i % 3 != 2) else 1  # 0=Entry, 1=Exit
            http_json(
                "POST",
                f"{base}/api/v1/tenants/{tenant}/gate/scan",
                {
                    "siteId": site,
                    "gateId": gate,
                    "direction": direction,
                    "token": qr["token"],
                    "scanId": str(uuid.uuid4()),
                },
                admin_tok,
            )
            count += 1
        return count

    with concurrent.futures.ThreadPoolExecutor(max_workers=len(sites)) as pool:
        seeded_scans = sum(pool.map(seed_site_scans, range(len(sites))))

    os.makedirs(os.path.dirname(args.output), exist_ok=True)
    fixture = {
        "generatedAtUtc": dt.datetime.now(dt.timezone.utc).isoformat(),
        "tenantId": tenant,
        "sites": sites,
        "gates": gates,
        "orgIds": org_ids,
        "workerIds": worker_ids,
        "equipmentIds": equipment_ids,
        "qrTokens": qr_tokens,
        "tokens": {
            "admin": admin_tok,
            "alice": alice_tok,
            "bob": bob_tok,
            "gate1": gate_pair["accessToken"],
            "carol": carol_pair["accessToken"],
        },
        "seededCounts": {
            "orgs": len(org_ids),
            "workers": len(worker_ids),
            "equipment": len(equipment_ids),
            "qrTokens": len(qr_tokens),
            "initialScans": seeded_scans,
        },
    }
    with open(args.output, "w", encoding="utf-8") as fh:
        json.dump(fixture, fh, indent=2)

    elapsed = time.monotonic() - t0
    print(
        f"[seed] Done in {elapsed:.1f}s -> {args.output} "
        f"({len(org_ids)} orgs, {len(worker_ids)} workers, {len(equipment_ids)} equipment, {seeded_scans} initial scans)"
    )


if __name__ == "__main__":
    main()
