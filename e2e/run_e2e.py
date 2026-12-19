#!/usr/bin/env python3
"""
Extensible Phase-Mounted E2E Functional & OCR/AI Fidelity Test Harness for DocumentaWeb.
Auto-discovers e2e/phases/phase_*.py in sorted order, runs each mounted phase against the
live Docker Compose stack, records per-phase results + OCR/AI fidelity metrics, and writes
e2e/results/e2e-report.{json,md}.
"""
from __future__ import annotations

import argparse
import datetime as dt
import importlib.util
import json
import os
import sys
import time
import traceback
from pathlib import Path

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT))

from client import E2EClient, E2EContext  # noqa: E402
from fixtures.generate_corpus import generate_corpus  # noqa: E402


def discover_phases(phases_dir: Path, phase_filter: str | None) -> list[Path]:
    files = sorted(phases_dir.glob("phase_*.py"))
    if phase_filter:
        token = phase_filter.strip().lower()
        files = [f for f in files if token in f.stem.lower()]
    return files


def load_phase_module(path: Path):
    spec = importlib.util.spec_from_file_location(path.stem, path)
    if spec is None or spec.loader is None:
        raise RuntimeError(f"Could not load phase module: {path}")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def write_markdown_report(out_path: Path, report: dict) -> None:
    lines = [
        "# DocumentaWeb Phase-Mounted E2E & OCR/AI Fidelity Report",
        "",
        f"- **Timestamp (UTC):** `{report['timestampUtc']}`",
        f"- **Target Stack:** `{report['baseUrl']}`",
        f"- **AI Mode:** `{report['aiMode']}` (`{report['aiProvider']}` / `{report['aiModel']}`)",
        f"- **Overall Status:** `{'PASSED' if report['passed'] else 'FAILED'}` ({report['phasesPassed']}/{report['phasesTotal']} phases passed in `{report['elapsedSeconds']:.1f}s`)",
        "",
        "## Mounted Phase Results",
        "",
        "| Phase | Title | Status | Checks | Duration |",
        "|---|---|---|---:|---:|",
    ]
    for p in report["phases"]:
        badge = "PASS" if p["passed"] else "FAIL"
        lines.append(
            f"| `{p['id']}` | {p['title']} | **{badge}** | {p['checksPassed']}/{p['checksTotal']} | {p['elapsedSeconds']:.2f}s |"
        )
        if not p["passed"] and p.get("error"):
            lines.append(f"| | Failure: `{p['error']}` | | | |")

    fidelity = report.get("metrics", {}).get("ocrAiFidelity")
    if fidelity:
        lines.extend([
            "",
            "## OCR Fidelity & AI Automatic Checks Scorecard",
            "",
            "| Metric | Measured | Gate Threshold | Status |",
            "|---|---:|---:|---|",
            f"| Policy Number Exact-Match | `{fidelity['policyMatchRate']*100:.1f}%` ({fidelity['policyMatches']}/{fidelity['policyTotal']}) | `>= {fidelity['policyMinRate']*100:.0f}%` | **{'PASS' if fidelity['policyMatchRate'] >= fidelity['policyMinRate'] else 'FAIL'}** |",
            f"| Tax ID (CUIT/RUT) Exact-Match | `{fidelity['taxIdMatchRate']*100:.1f}%` ({fidelity['taxIdMatches']}/{fidelity['taxIdTotal']}) | `>= {fidelity['taxIdMinRate']*100:.0f}%` | **{'PASS' if fidelity['taxIdMatchRate'] >= fidelity['taxIdMinRate'] else 'FAIL'}** |",
            f"| Expiry Date Accuracy | `{fidelity['expiryMatchRate']*100:.1f}%` ({fidelity['expiryMatches']}/{fidelity['expiryTotal']}) | `>= {fidelity['expiryMinRate']*100:.0f}%` | **{'PASS' if fidelity['expiryMatchRate'] >= fidelity['expiryMinRate'] else 'FAIL'}** |",
            f"| Mismatch / Statutory Failure Recall | `{fidelity['mismatchRecall']*100:.1f}%` ({fidelity['mismatchDetected']}/{fidelity['mismatchExpected']}) | `= 100%` | **{'PASS' if fidelity['mismatchRecall'] >= 1.0 else 'FAIL'}** |",
            f"| Tier-0 Zero-Token PDF Short-Circuit | `{fidelity['tierZeroRate']*100:.1f}%` ({fidelity['tierZeroHits']}/{fidelity['tierZeroExpected']}) | `= 100%` | **{'PASS' if fidelity['tierZeroRate'] >= 1.0 else 'FAIL'}** |",
            f"| SHA-256 Content Cache Hit | `{fidelity['cacheHit']}` | `True` | **{'PASS' if fidelity['cacheHit'] else 'FAIL'}** |",
            f"| Four-Eyes Auto-Approval Violations | `{fidelity['autoApprovalViolations']}` | `0` | **{'PASS' if fidelity['autoApprovalViolations'] == 0 else 'FAIL'}** |",
        ])

    out_path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--base-url", required=True)
    parser.add_argument("--mock-ai-url", default="")
    parser.add_argument("--ai-mode", choices=["mock", "ollama", "live"], default="mock")
    parser.add_argument("--ai-endpoint-internal", default="http://mock-ai:8090")
    parser.add_argument("--ai-provider", default="Ollama")
    parser.add_argument("--ai-model", default="documenta-ocr")
    parser.add_argument("--ai-api-key", default=os.environ.get("E2E_AI_API_KEY", ""))
    parser.add_argument("--phase", default=None, help="Optional substring filter, e.g. '05' or 'ocr'")
    parser.add_argument("--compose-project", default="documenta-e2e")
    parser.add_argument("--results-dir", default=str(ROOT / "results"))
    parser.add_argument("--quiet", action="store_true")
    args = parser.parse_args()

    fixtures_dir = ROOT / "fixtures" / "generated"
    generate_corpus(fixtures_dir)

    ctx = E2EContext(
        client=E2EClient(args.base_url),
        mock_ai_url=args.mock_ai_url.rstrip("/"),
        ai_mode=args.ai_mode,
        ai_endpoint_internal=args.ai_endpoint_internal,
        ai_provider=args.ai_provider,
        ai_model=args.ai_model,
        ai_api_key=args.ai_api_key,
        fixtures_dir=fixtures_dir,
        compose_project=args.compose_project,
    )

    phase_files = discover_phases(ROOT / "phases", args.phase)
    if not phase_files:
        print(f"FAILED: No E2E phases matched filter '{args.phase}'.", file=sys.stderr)
        return 2

    t0 = time.monotonic()
    phase_reports: list[dict] = []
    all_passed = True

    for pfile in phase_files:
        mod = load_phase_module(pfile)
        title = getattr(mod, "PHASE_TITLE", pfile.stem)
        p_start = time.monotonic()
        checks: list[str] = []
        error_msg = None
        passed = True
        try:
            checks = mod.run(ctx) or []
        except Exception as exc:
            passed = False
            all_passed = False
            error_msg = f"{type(exc).__name__}: {exc}"
            if not args.quiet:
                traceback.print_exc()

        elapsed = time.monotonic() - p_start
        phase_reports.append({
            "id": pfile.stem,
            "title": title,
            "passed": passed,
            "checksPassed": len(checks) if passed else max(0, len(checks)),
            "checksTotal": max(1, len(checks)),
            "checks": checks,
            "elapsedSeconds": round(elapsed, 2),
            "error": error_msg,
        })
        if not args.quiet or not passed:
            mark = "PASS" if passed else "FAIL"
            print(f"  [{mark}] {pfile.stem}: {title} ({len(checks)} checks, {elapsed:.2f}s)" + (f" -> {error_msg}" if error_msg else ""))

    total_elapsed = time.monotonic() - t0
    passed_count = sum(1 for p in phase_reports if p["passed"])
    report = {
        "timestampUtc": dt.datetime.now(dt.timezone.utc).isoformat(),
        "baseUrl": args.base_url,
        "aiMode": args.ai_mode,
        "aiProvider": args.ai_provider,
        "aiModel": args.ai_model,
        "passed": all_passed,
        "phasesPassed": passed_count,
        "phasesTotal": len(phase_reports),
        "elapsedSeconds": round(total_elapsed, 2),
        "phases": phase_reports,
        "metrics": ctx.metrics,
    }

    results_dir = Path(args.results_dir)
    results_dir.mkdir(parents=True, exist_ok=True)
    (results_dir / "e2e-report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    write_markdown_report(results_dir / "e2e-report.md", report)

    fidelity = ctx.metrics.get("ocrAiFidelity")
    fidelity_summary = ""
    if fidelity:
        fidelity_summary = (
            f" | OCR/AI Fidelity: policy={fidelity['policyMatchRate']*100:.0f}% "
            f"taxId={fidelity['taxIdMatchRate']*100:.0f}% "
            f"expiry={fidelity['expiryMatchRate']*100:.0f}% "
            f"mismatchRecall={fidelity['mismatchRecall']*100:.0f}% "
            f"tier0={fidelity['tierZeroRate']*100:.0f}%"
        )

    if all_passed:
        print(
            f"✅ E2E Harness PASSED ({passed_count}/{len(phase_reports)} phases in {total_elapsed:.1f}s, "
            f"aiMode={args.ai_mode}){fidelity_summary}"
        )
        return 0

    print(
        f"❌ E2E Harness FAILED ({passed_count}/{len(phase_reports)} phases passed in {total_elapsed:.1f}s)",
        file=sys.stderr,
    )
    return 1


if __name__ == "__main__":
    sys.exit(main())
