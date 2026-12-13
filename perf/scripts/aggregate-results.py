#!/usr/bin/env python3
"""
Aggregates all 6 k6 scenario summaries + container/MongoDB resource telemetry into:
  1. Normalized machine-readable summary JSON (suitable for perf/baseline.json & perf-gate.py)
  2. Concise Markdown performance report
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import platform
import subprocess


SCENARIOS = [
    "01-read-clearance-stress",
    "02-gate-scan-burst",
    "03-mixed-capacity-breakpoint",
    "04-auth-concurrency",
    "05-blazor-ssr-and-static",
    "06-soak-stability",
]


def load_json(path: str) -> dict:
    if not os.path.isfile(path):
        return {}
    with open(path, encoding="utf-8") as fh:
        return json.load(fh)


def git_sha() -> str:
    res = subprocess.run(["git", "rev-parse", "--short", "HEAD"], capture_output=True, text=True, check=False)
    return res.stdout.strip() if res.returncode == 0 else "unknown"


def compute_cpu_ms_per_req(res_entry: dict, total_reqs: int, container_name: str) -> float:
    c = res_entry.get("containers", {}).get(container_name)
    dur = float(res_entry.get("durationSec", 0.0))
    if not c or dur <= 0 or total_reqs <= 0:
        return 0.0
    # 100% CPU = 1 core = 1000 CPU-ms per wall-second
    total_cpu_ms = (float(c["cpuAvgPct"]) / 100.0) * dur * 1000.0
    return round(total_cpu_ms / total_reqs, 3)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--results-dir", required=True)
    parser.add_argument("--out-json", required=True)
    parser.add_argument("--out-md", required=True)
    parser.add_argument("--label", default="baseline")
    args = parser.parse_args()

    fixture = load_json(os.path.join(args.results_dir, "fixture.json"))
    scenarios_out = {}

    for name in SCENARIOS:
        k6 = load_json(os.path.join(args.results_dir, f"{name}.json"))
        res = load_json(os.path.join(args.results_dir, f"{name}.resources.json"))
        if not k6:
            continue
        metrics = k6.get("metrics", {})
        total_reqs = int(metrics.get("totalRequests", 0))
        mongo_ops = int(res.get("mongo", {}).get("totalOps", 0))
        web_stats = res.get("containers", {}).get("documenta-web-1", {})
        mongo_stats = res.get("containers", {}).get("documenta-mongo-1", {})

        entry = {
            "category": k6.get("category"),
            "metrics": metrics,
            "efficiency": {
                "webCpuAvgPct": web_stats.get("cpuAvgPct", 0.0),
                "webCpuPeakPct": web_stats.get("cpuPeakPct", 0.0),
                "webCpuMsPerReq": compute_cpu_ms_per_req(res, total_reqs, "documenta-web-1"),
                "webMemAvgMb": web_stats.get("memAvgMb", 0.0),
                "webMemPeakMb": web_stats.get("memPeakMb", 0.0),
                "webMemSlopeMbPerMin": web_stats.get("memSlopeMbPerMin", 0.0),
                "mongoCpuAvgPct": mongo_stats.get("cpuAvgPct", 0.0),
                "mongoCpuMsPerReq": compute_cpu_ms_per_req(res, total_reqs, "documenta-mongo-1"),
                "mongoMemPeakMb": mongo_stats.get("memPeakMb", 0.0),
                "mongoTotalOps": mongo_ops,
                "mongoOpsPerReq": round(mongo_ops / total_reqs, 2) if total_reqs > 0 else 0.0,
            },
        }
        for extra_key in ("endpointsMs", "gateScan", "capacity", "auth", "ui", "soak"):
            if extra_key in k6:
                entry[extra_key] = k6[extra_key]
        scenarios_out[name] = entry

    s01 = scenarios_out.get("01-read-clearance-stress", {})
    s02 = scenarios_out.get("02-gate-scan-burst", {})
    s03 = scenarios_out.get("03-mixed-capacity-breakpoint", {})
    s04 = scenarios_out.get("04-auth-concurrency", {})
    s05 = scenarios_out.get("05-blazor-ssr-and-static", {})
    s06 = scenarios_out.get("06-soak-stability", {})

    headline = {
        "p0": {
            "mixedMaxSustainableVus": s03.get("capacity", {}).get("maxSustainableVus", 0),
            "mixedMaxSustainableRps": s03.get("capacity", {}).get("maxSustainableRps", 0.0),
            "mixedPeakObservedRps": s03.get("capacity", {}).get("peakObservedRps", 0.0),
            "readStressAvgRps": s01.get("metrics", {}).get("rpsAvg", 0.0),
            "readClearanceP95Ms": s01.get("endpointsMs", {}).get("clearance_p95", 0.0),
            "readGateLogsP95Ms": s01.get("endpointsMs", {}).get("gate_logs_p95", 0.0),
            "gateScanBurstAvgRps": s02.get("metrics", {}).get("rpsAvg", 0.0),
            "gateScanBurstP95Ms": s02.get("gateScan", {}).get("p95Ms", 0.0),
            "gateScan409Conflicts": s02.get("gateScan", {}).get("conflicts409", 0),
            "authConcurrencyAvgRps": s04.get("metrics", {}).get("rpsAvg", 0.0),
            "authRefreshP95Ms": s04.get("auth", {}).get("refreshP95Ms", 0.0),
            "blazorAndStaticAvgRps": s05.get("metrics", {}).get("rpsAvg", 0.0),
        },
        "p1": {
            "mixedWebCpuMsPerReq": s03.get("efficiency", {}).get("webCpuMsPerReq", 0.0),
            "mixedMongoCpuMsPerReq": s03.get("efficiency", {}).get("mongoCpuMsPerReq", 0.0),
            "mixedMongoOpsPerReq": s03.get("efficiency", {}).get("mongoOpsPerReq", 0.0),
            "mixedWebPeakMemMb": s03.get("efficiency", {}).get("webMemPeakMb", 0.0),
            "gateScanWebCpuMsPerReq": s02.get("efficiency", {}).get("webCpuMsPerReq", 0.0),
            "gateScanMongoOpsPerReq": s02.get("efficiency", {}).get("mongoOpsPerReq", 0.0),
            "soakWebMemPeakMb": s06.get("efficiency", {}).get("webMemPeakMb", 0.0),
            "soakWebMemSlopeMbPerMin": s06.get("efficiency", {}).get("webMemSlopeMbPerMin", 0.0),
            "soakP95Ms": s06.get("metrics", {}).get("latencyMs", {}).get("p95", 0.0),
        },
    }

    summary = {
        "schemaVersion": "1.0",
        "label": args.label,
        "generatedAtUtc": dt.datetime.now(dt.timezone.utc).isoformat(),
        "gitSha": git_sha(),
        "environment": {
            "os": platform.platform(),
            "arch": platform.machine(),
            "limits": {
                "web": "1.0 CPU / 512 MB",
                "mongo": "1.0 CPU / 1024 MB",
                "minio": "1.0 CPU / 512 MB",
            },
            "seeded": fixture.get("seededCounts", {}),
        },
        "headline": headline,
        "scenarios": scenarios_out,
    }

    os.makedirs(os.path.dirname(args.out_json), exist_ok=True)
    with open(args.out_json, "w", encoding="utf-8") as fh:
        json.dump(summary, fh, indent=2)

    # Render Markdown report
    lines = [
        f"# DocumentaWeb Performance & Capacity Report ({args.label})",
        "",
        f"- **Generated:** `{summary['generatedAtUtc']}`",
        f"- **Commit:** `{summary['gitSha']}`",
        f"- **Container Limits:** `web` {summary['environment']['limits']['web']} | `mongo` {summary['environment']['limits']['mongo']} | `minio` {summary['environment']['limits']['minio']}",
        f"- **Seeded Dataset:** `{json.dumps(summary['environment']['seeded'])}`",
        "",
        "## Headline P0 Metrics — Throughput & Concurrent Users",
        "",
        "| Metric | Measured Value |",
        "|---|---:|",
        f"| Mixed Max Sustainable Concurrent Users (within P95 ≤ 250ms & Err ≤ 1%) | **{headline['p0']['mixedMaxSustainableVus']} VUs** |",
        f"| Mixed Max Sustainable Throughput (within SLO) | **{headline['p0']['mixedMaxSustainableRps']} req/s** |",
        f"| Mixed Peak Observed Throughput (saturation ceiling) | **{headline['p0']['mixedPeakObservedRps']} req/s** |",
        f"| Read/Clearance Stress Avg Throughput | **{headline['p0']['readStressAvgRps']} req/s** |",
        f"| Read Clearance P95 Latency | **{headline['p0']['readClearanceP95Ms']} ms** |",
        f"| Read Gate Logs P95 Latency | **{headline['p0']['readGateLogsP95Ms']} ms** |",
        f"| Gate Scan Write Burst Avg Throughput | **{headline['p0']['gateScanBurstAvgRps']} scans/s** |",
        f"| Gate Scan Write Burst P95 Latency | **{headline['p0']['gateScanBurstP95Ms']} ms** |",
        f"| Gate Scan `409 Concurrency` Conflicts | **{headline['p0']['gateScan409Conflicts']}** |",
        f"| Auth Concurrency Avg Throughput | **{headline['p0']['authConcurrencyAvgRps']} req/s** |",
        f"| Auth Refresh P95 Latency | **{headline['p0']['authRefreshP95Ms']} ms** |",
        f"| Blazor SSR & Static Assets Avg Throughput | **{headline['p0']['blazorAndStaticAvgRps']} req/s** |",
        "",
        "## Headline P1 Metrics — Resource Efficiency",
        "",
        "| Metric | Measured Value |",
        "|---|---:|",
        f"| Mixed Web CPU per Request | **{headline['p1']['mixedWebCpuMsPerReq']} CPU-ms/req** |",
        f"| Mixed MongoDB CPU per Request | **{headline['p1']['mixedMongoCpuMsPerReq']} CPU-ms/req** |",
        f"| Mixed MongoDB Ops per Request | **{headline['p1']['mixedMongoOpsPerReq']} ops/req** |",
        f"| Mixed Web Peak Memory RSS | **{headline['p1']['mixedWebPeakMemMb']} MB** |",
        f"| Gate Scan Web CPU per Scan | **{headline['p1']['gateScanWebCpuMsPerReq']} CPU-ms/scan** |",
        f"| Gate Scan MongoDB Ops per Scan | **{headline['p1']['gateScanMongoOpsPerReq']} ops/scan** |",
        f"| Soak Web Peak Memory RSS | **{headline['p1']['soakWebMemPeakMb']} MB** |",
        f"| Soak Memory Slope | **{headline['p1']['soakWebMemSlopeMbPerMin']} MB/min** |",
        f"| Soak P95 Latency | **{headline['p1']['soakP95Ms']} ms** |",
        "",
        "## Mixed Concurrency Capacity Ladder (`03-mixed-capacity-breakpoint`)",
        "",
        "| Concurrent VUs | Requests | RPS | P50 (ms) | P95 (ms) | P99 (ms) | Error % | Within SLO |",
        "|---:|---:|---:|---:|---:|---:|---:|:---:|",
    ]

    for step in s03.get("capacity", {}).get("ladder", []):
        slo_mark = "PASS" if step["withinSlo"] else "BREACH"
        lines.append(
            f"| {step['vus']} | {step['requests']} | {step['rps']} | {step['p50Ms']} | {step['p95Ms']} | {step['p99Ms']} | {step['errorRatePct']}% | {slo_mark} |"
        )

    lines.extend([
        "",
        "## Scenario Overview",
        "",
        "| Scenario | Total Reqs | Avg RPS | P50 (ms) | P95 (ms) | P99 (ms) | Err % | Web CPU Avg/Peak | Web Mem Peak | Mongo Ops/Req |",
        "|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|",
    ])
    for name, s in scenarios_out.items():
        m = s["metrics"]
        e = s["efficiency"]
        lat = m["latencyMs"]
        lines.append(
            f"| `{name}` | {m['totalRequests']} | {m['rpsAvg']} | {lat['p50']} | {lat['p95']} | {lat['p99']} | "
            f"{m['errorRatePct']}% | {e['webCpuAvgPct']}% / {e['webCpuPeakPct']}% | {e['webMemPeakMb']} MB | {e['mongoOpsPerReq']} |"
        )

    os.makedirs(os.path.dirname(args.out_md), exist_ok=True)
    with open(args.out_md, "w", encoding="utf-8") as fh:
        fh.write("\n".join(lines) + "\n")

    print(f"[aggregate] Wrote {args.out_json} and {args.out_md}")


if __name__ == "__main__":
    main()
