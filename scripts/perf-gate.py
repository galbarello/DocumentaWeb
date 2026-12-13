#!/usr/bin/env python3
"""
DocumentaWeb Performance Baseline & Improvement Gate.
Compares a stress-test run-summary.json against perf/baseline.json:
  --mode regression : fails if P0 throughput/VUs regress > 5% or P1 efficiency regresses > 10%
  --mode target-20  : enforces >= +20% improvement on P0 throughput & concurrency and >= 20% P1 efficiency gains
"""
from __future__ import annotations

import argparse
import json
import sys


# (section, key, label, higher_is_better, priority)
CHECKS = [
    ("p0", "mixedMaxSustainableVus", "Mixed Max Sustainable VUs", True, "P0"),
    ("p0", "mixedMaxSustainableRps", "Mixed Max Sustainable RPS", True, "P0"),
    ("p0", "mixedPeakObservedRps", "Mixed Peak Observed RPS", True, "P0"),
    ("p0", "readStressAvgRps", "Read Stress Avg RPS", True, "P0"),
    ("p0", "gateScanBurstAvgRps", "Gate Scan Burst Avg RPS", True, "P0"),
    ("p0", "readGateLogsP95Ms", "Gate Logs P95 Latency (ms)", False, "P0"),
    ("p1", "mixedWebCpuMsPerReq", "Mixed Web CPU-ms/req", False, "P1"),
    ("p1", "mixedMongoOpsPerReq", "Mixed MongoDB Ops/req", False, "P1"),
    ("p1", "mixedWebPeakMemMb", "Mixed Web Peak Memory (MB)", False, "P1"),
    ("p1", "gateScanWebCpuMsPerReq", "Gate Scan Web CPU-ms/scan", False, "P1"),
]


def load(path: str) -> dict:
    with open(path, encoding="utf-8") as fh:
        return json.load(fh)


def pct_improvement(base: float, curr: float, higher_is_better: bool) -> float | None:
    if base == 0:
        return None
    if higher_is_better:
        return ((curr - base) / base) * 100.0
    return ((base - curr) / base) * 100.0


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--baseline", default="perf/baseline.json")
    parser.add_argument("--current", required=True)
    parser.add_argument("--mode", choices=["regression", "target-20"], default="regression")
    parser.add_argument("--max-p0-regression-pct", type=float, default=5.0)
    parser.add_argument("--max-p1-regression-pct", type=float, default=10.0)
    parser.add_argument("--min-target-improvement-pct", type=float, default=20.0)
    args = parser.parse_args()

    base_h = load(args.baseline).get("headline", {})
    curr_h = load(args.current).get("headline", {})

    print(f"\n=== DocumentaWeb Performance Gate (mode={args.mode}) ===")
    failures = []

    for section, key, label, higher_is_better, prio in CHECKS:
        b = float(base_h.get(section, {}).get(key, 0.0))
        c = float(curr_h.get(section, {}).get(key, 0.0))
        imp = pct_improvement(b, c, higher_is_better)

        if imp is None:
            print(f"  [SKIP] [{prio}] {label:32s} base={b} -> curr={c} (baseline is 0)")
            continue

        if args.mode == "regression":
            limit = -args.max_p0_regression_pct if prio == "P0" else -args.max_p1_regression_pct
            passed = imp >= limit
        else:
            passed = imp >= args.min_target_improvement_pct

        status = "PASS" if passed else "FAIL"
        sign = "+" if imp >= 0 else ""
        print(f"  [{status}] [{prio}] {label:32s} {b:>8.2f} -> {c:>8.2f} ({sign}{imp:.1f}%)")
        if not passed:
            failures.append(f"[{prio}] {label}: {sign}{imp:.1f}%")

    if failures:
        print(f"\nFAILED: {len(failures)} performance gate check(s) did not pass:")
        for f in failures:
            print(f"  - {f}")
        sys.exit(1)

    print("\nPASSED: All performance gate criteria met!")


if __name__ == "__main__":
    main()
