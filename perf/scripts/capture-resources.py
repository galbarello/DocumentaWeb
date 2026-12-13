#!/usr/bin/env python3
"""
Samples Docker container resource metrics (CPU %, Memory RSS MB, Net/Block I/O) at 1 Hz
and MongoDB serverStatus opcounters before/after a load scenario.
"""
from __future__ import annotations

import argparse
import json
import re
import signal
import subprocess
import sys
import time


STOP = False


def handle_signal(_signum, _frame):
    global STOP
    STOP = True


def parse_size_mb(raw: str) -> float:
    m = re.match(r"^\s*([0-9]+(?:\.[0-9]+)?)\s*([KMGTP]?i?B)\s*$", raw, re.IGNORECASE)
    if not m:
        return 0.0
    val = float(m.group(1))
    unit = m.group(2).lower()
    factors = {
        "b": 1 / (1024 * 1024),
        "kb": 1 / 1000,
        "kib": 1 / 1024,
        "mb": 1.0,
        "mib": 1.048576,
        "gb": 1000.0,
        "gib": 1024.0,
        "tb": 1000000.0,
        "tib": 1048576.0,
    }
    return val * factors.get(unit, 1.0)


def parse_pct(raw: str) -> float:
    return float(raw.strip().rstrip("%") or "0")


def sample_docker_stats(containers: list[str]) -> dict:
    cmd = ["docker", "stats", "--no-stream", "--format", "{{json .}}", *containers]
    res = subprocess.run(cmd, capture_output=True, text=True, check=False)
    if res.returncode != 0:
        return {}
    out = {}
    for line in res.stdout.splitlines():
        line = line.strip()
        if not line:
            continue
        try:
            row = json.loads(line)
        except json.JSONDecodeError:
            continue
        name = row.get("Name", "")
        mem_parts = row.get("MemUsage", "0MiB / 0MiB").split("/")
        net_parts = row.get("NetIO", "0B / 0B").split("/")
        out[name] = {
            "cpuPct": parse_pct(row.get("CPUPerc", "0%")),
            "memMb": round(parse_size_mb(mem_parts[0]), 2),
            "memLimitMb": round(parse_size_mb(mem_parts[1]), 2) if len(mem_parts) > 1 else 0.0,
            "netRxMb": round(parse_size_mb(net_parts[0]), 3),
            "netTxMb": round(parse_size_mb(net_parts[1]), 3) if len(net_parts) > 1 else 0.0,
        }
    return out


def to_int(val) -> int:
    if isinstance(val, (int, float)):
        return int(val)
    if isinstance(val, str):
        return int(float(val))
    if isinstance(val, dict):
        if "$numberLong" in val:
            return int(val["$numberLong"])
        if "$numberInt" in val:
            return int(val["$numberInt"])
        if "low" in val:
            return int(val.get("low", 0)) + (int(val.get("high", 0)) << 32)
    return 0


def query_mongo_status(mongo_container: str) -> dict:
    js = (
        "const s = db.adminCommand({serverStatus: 1});"
        "const o = s.opcounters || {};"
        "print(JSON.stringify({"
        "opcounters: {"
        "insert: Number(o.insert || 0), query: Number(o.query || 0), update: Number(o.update || 0),"
        "delete: Number(o.delete || 0), getmore: Number(o.getmore || 0), command: Number(o.command || 0)"
        "},"
        "connections: Number((s.connections && s.connections.current) || 0),"
        "residentMb: Number((s.mem && s.mem.resident) || 0)"
        "}));"
    )
    cmd = [
        "docker",
        "exec",
        mongo_container,
        "mongosh",
        "--quiet",
        "-u",
        "documenta",
        "-p",
        "dev-only-password",
        "--authenticationDatabase",
        "admin",
        "--eval",
        js,
    ]
    res = subprocess.run(cmd, capture_output=True, text=True, check=False)
    if res.returncode != 0:
        return {}
    for line in reversed(res.stdout.splitlines()):
        line = line.strip()
        if line.startswith("{"):
            try:
                return json.loads(line)
            except json.JSONDecodeError:
                pass
    return {}


def summarize_series(samples: list[dict], containers: list[str], duration_sec: float) -> dict:
    summary = {}
    for c in containers:
        cpus = [s["containers"][c]["cpuPct"] for s in samples if c in s["containers"]]
        mems = [s["containers"][c]["memMb"] for s in samples if c in s["containers"]]
        if not cpus:
            continue
        mem_start = mems[0]
        mem_end = mems[-1]
        slope_per_min = ((mem_end - mem_start) / max(duration_sec, 1.0)) * 60.0
        summary[c] = {
            "samples": len(cpus),
            "cpuAvgPct": round(sum(cpus) / len(cpus), 2),
            "cpuPeakPct": round(max(cpus), 2),
            "memStartMb": round(mem_start, 2),
            "memEndMb": round(mem_end, 2),
            "memAvgMb": round(sum(mems) / len(mems), 2),
            "memPeakMb": round(max(mems), 2),
            "memSlopeMbPerMin": round(slope_per_min, 2),
        }
    return summary


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", required=True)
    parser.add_argument("--containers", nargs="+", default=["documenta-web-1", "documenta-mongo-1", "documenta-minio-1"])
    parser.add_argument("--mongo-container", default="documenta-mongo-1")
    parser.add_argument("--interval", type=float, default=1.0)
    args = parser.parse_args()

    signal.signal(signal.SIGTERM, handle_signal)
    signal.signal(signal.SIGINT, handle_signal)

    t0 = time.monotonic()
    mongo_before = query_mongo_status(args.mongo_container)
    samples = []

    while not STOP:
        loop_start = time.monotonic()
        snap = sample_docker_stats(args.containers)
        if snap:
            samples.append({"tSec": round(loop_start - t0, 2), "containers": snap})
        elapsed = time.monotonic() - loop_start
        sleep_for = max(0.05, args.interval - elapsed)
        end_wait = time.monotonic() + sleep_for
        while not STOP and time.monotonic() < end_wait:
            time.sleep(0.05)

    duration_sec = max(0.1, time.monotonic() - t0)
    mongo_after = query_mongo_status(args.mongo_container)

    mongo_delta = {}
    if mongo_before.get("opcounters") and mongo_after.get("opcounters"):
        for k in ("insert", "query", "update", "delete", "getmore", "command"):
            mongo_delta[k] = max(0, to_int(mongo_after["opcounters"].get(k, 0)) - to_int(mongo_before["opcounters"].get(k, 0)))
        mongo_delta["totalOps"] = sum(mongo_delta.values())
        mongo_delta["peakConnections"] = max(
            to_int(mongo_before.get("connections", 0)),
            to_int(mongo_after.get("connections", 0)),
        )
        mongo_delta["residentMbAfter"] = to_int(mongo_after.get("residentMb", 0))

    report = {
        "durationSec": round(duration_sec, 2),
        "containers": summarize_series(samples, args.containers, duration_sec),
        "mongo": mongo_delta,
    }
    with open(args.output, "w", encoding="utf-8") as fh:
        json.dump(report, fh, indent=2)


if __name__ == "__main__":
    main()
