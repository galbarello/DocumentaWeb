#!/usr/bin/env python3
"""
DocumentaWeb Deterministic Code Health Gate (0.00 - 1.00)
Evaluates 6 weighted engineering dimensions and enforces:
  - Composite Code Health Score >= 0.95 (default)
  - Every individual dimension >= 0.85
  - Domain + Infrastructure line coverage >= 85%
  - Console + Web line coverage >= 75%
"""
import argparse
import glob
import json
import os
import re
import sys
import xml.etree.ElementTree as ET


def find_prod_files(exts):
    files = []
    for proj in ("Documenta.Infrastructure", "Documenta.Domain", "Documenta.Web", "Documenta.Console"):
        for ext in exts:
            for path in glob.glob(f"{proj}/**/*{ext}", recursive=True):
                norm = path.replace("\\", "/")
                if "/bin/" in norm or "/obj/" in norm:
                    continue
                files.append(norm)
    return sorted(files)


def score_static_hygiene():
    notes = []
    score = 1.0
    if not os.path.isfile(".editorconfig"):
        score -= 0.10
        notes.append("Missing .editorconfig")

    props = open("Directory.Build.props", encoding="utf-8").read() if os.path.isfile("Directory.Build.props") else ""
    for req_tag, label in [
        ("<TreatWarningsAsErrors>true</TreatWarningsAsErrors>", "TreatWarningsAsErrors"),
        ("<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>", "EnforceCodeStyleInBuild"),
        ("<Nullable>enable</Nullable>", "Nullable"),
    ]:
        if req_tag not in props:
            score -= 0.10
            notes.append(f"Missing {label} in Directory.Build.props")

    if "latest-recommended" not in props and "latest-all" not in props:
        score -= 0.10
        notes.append("AnalysisLevel is not latest-recommended or latest-all")

    bare_catch_rx = re.compile(r"^\s*catch\s*($|\{)", re.M)
    bare_catches = []
    for path in find_prod_files([".cs", ".razor"]):
        for idx, line in enumerate(open(path, encoding="utf-8"), 1):
            if bare_catch_rx.match(line):
                bare_catches.append(f"{path}:{idx}")
    if bare_catches:
        score -= 0.05 * len(bare_catches)
        notes.append(f"{len(bare_catches)} bare catch block(s): {', '.join(bare_catches[:5])}")

    return max(0.0, round(score, 4)), notes


def score_file_modularity():
    notes = []
    score = 1.0
    over_650 = []
    between_501_650 = []

    for path in find_prod_files([".cs", ".razor", ".js"]):
        line_count = sum(1 for _ in open(path, encoding="utf-8"))
        if line_count > 650:
            over_650.append((line_count, path))
        elif line_count > 500:
            between_501_650.append((line_count, path))

    if over_650:
        score -= 0.06 * len(over_650)
        notes.append(f"{len(over_650)} file(s) > 650 lines: " + ", ".join(f"{p} ({n})" for n, p in sorted(over_650, reverse=True)[:5]))
    if len(between_501_650) > 5:
        extra = len(between_501_650) - 5
        score -= 0.02 * extra
        notes.append(f"{len(between_501_650)} files in 501-650 lines (allowance: 5)")

    return max(0.0, round(score, 4)), notes


def score_method_complexity():
    notes = []
    score = 1.0
    method_rx = re.compile(
        r"^\s*(public|private|internal|protected)\s+"
        r"(?!.*\b(class|record|struct|interface|enum)\b)"
        r"(?:static\s+)?(?:async\s+)?(?:override\s+)?(?:virtual\s+)?"
        r"[\w<>\?,\s\[\]\(\)]+\s+(\w+)\s*\("
    )
    high_cc = []
    long_methods = []

    for path in find_prod_files([".cs"]):
        lines = open(path, encoding="utf-8").readlines()
        for i, line in enumerate(lines):
            m = method_rx.match(line)
            if not m or line.strip().startswith("//") or "=>" in line or line.strip().endswith(";"):
                continue
            # Check if expression-bodied on subsequent signature lines
            sig_has_arrow = False
            for k in range(i, min(len(lines), i + 12)):
                if "=>" in lines[k] and "{" not in lines[k]:
                    sig_has_arrow = True
                    break
                if "{" in lines[k]:
                    break
            if sig_has_arrow:
                continue

            depth = 0
            started = False
            branches = 1
            end = i
            for j in range(i, min(len(lines), i + 600)):
                l = lines[j]
                if "{" in l:
                    depth += l.count("{")
                    started = True
                if "}" in l:
                    depth -= l.count("}")
                branches += len(re.findall(r"\b(if|else if|case|for|foreach|while|catch|\?\?|&&|\|\|)\b", l))
                end = j
                if started and depth <= 0:
                    break

            length = end - i + 1
            if branches > 15:
                high_cc.append((branches, length, f"{path}:{i+1} ({m.group(3)})"))
            if length > 125:
                long_methods.append((length, branches, f"{path}:{i+1} ({m.group(3)})"))

    if high_cc:
        score -= 0.05 * len(high_cc)
        notes.append(f"{len(high_cc)} method(s) with CC > 15: " + ", ".join(x[2] for x in sorted(high_cc, reverse=True)[:4]))
    if len(long_methods) > 8:
        extra = len(long_methods) - 8
        score -= 0.02 * extra
        notes.append(f"{len(long_methods)} method(s) > 125 lines (allowance: 8)")

    return max(0.0, round(score, 4)), notes


def score_dry_and_ui():
    notes = []
    score = 1.0

    resolve_defs = 0
    for path in find_prod_files([".cs", ".razor"]):
        txt = open(path, encoding="utf-8").read()
        resolve_defs += len(re.findall(r"\bstring\s+ResolveActiveTenant\s*\(", txt))
    if resolve_defs > 1:
        score -= 0.05 * (resolve_defs - 1)
        notes.append(f"Duplicated ResolveActiveTenant definitions: {resolve_defs} (expected 1)")

    inline_styles = 0
    for path in find_prod_files([".razor"]):
        txt = open(path, encoding="utf-8").read()
        inline_styles += len(re.findall(r'style="[^"]+"', txt))
    if inline_styles > 25:
        score -= min(0.35, 0.005 * (inline_styles - 25))
        notes.append(f"Inline style attributes in Razor: {inline_styles} (target <= 25)")

    slug_sprawl = 0
    for path in find_prod_files([".cs"]):
        if path.endswith("SlugNormalizer.cs"):
            continue
        txt = open(path, encoding="utf-8").read()
        slug_sprawl += len(re.findall(r"\.Trim\(\)\.ToLowerInvariant\(\)", txt))
    if slug_sprawl > 15:
        score -= min(0.25, 0.005 * (slug_sprawl - 15))
        notes.append(f"Raw .Trim().ToLowerInvariant() outside SlugNormalizer: {slug_sprawl} (target <= 15)")

    return max(0.0, round(score, 4)), notes


def score_coverage(coverage_xml, min_domain_infra, min_rest):
    notes = []
    if not coverage_xml or not os.path.isfile(coverage_xml):
        return 0.0, ["Missing Cobertura XML report (run dotnet test with coverlet.collector)"], False

    root = ET.parse(coverage_xml).getroot()
    pkg_stats = {}
    for pkg in root.findall("./packages/package"):
        name = pkg.attrib["name"]
        lines = pkg.findall("./classes/class/lines/line")
        covered = sum(1 for l in lines if int(l.attrib["hits"]) > 0)
        total = len(lines)
        pkg_stats[name] = (covered, total)

    di_cov = pkg_stats.get("Documenta.Domain", (0, 0))[0] + pkg_stats.get("Documenta.Infrastructure", (0, 0))[0]
    di_tot = pkg_stats.get("Documenta.Domain", (0, 0))[1] + pkg_stats.get("Documenta.Infrastructure", (0, 0))[1]
    rest_cov = pkg_stats.get("Documenta.Console", (0, 0))[0] + pkg_stats.get("Documenta.Web", (0, 0))[0]
    rest_tot = pkg_stats.get("Documenta.Console", (0, 0))[1] + pkg_stats.get("Documenta.Web", (0, 0))[1]

    di_pct = (di_cov / di_tot * 100.0) if di_tot else 0.0
    rest_pct = (rest_cov / rest_tot * 100.0) if rest_tot else 0.0

    di_score = min(1.0, di_pct / (min_domain_infra + 2.0))
    rest_score = min(1.0, rest_pct / (min_rest + 2.0))
    score = round(0.55 * di_score + 0.45 * rest_score, 4)

    hard_ok = True
    notes.append(f"Domain+Infra: {di_pct:.2f}% ({di_cov}/{di_tot}, min {min_domain_infra:.0f}%)")
    notes.append(f"Console+Web:  {rest_pct:.2f}% ({rest_cov}/{rest_tot}, min {min_rest:.0f}%)")
    if di_pct < min_domain_infra:
        hard_ok = False
        notes.append(f"FAIL: Domain+Infra coverage {di_pct:.2f}% < {min_domain_infra:.0f}%")
    if rest_pct < min_rest:
        hard_ok = False
        notes.append(f"FAIL: Console+Web coverage {rest_pct:.2f}% < {min_rest:.0f}%")

    return score, notes, hard_ok


def score_architecture_and_security():
    notes = []
    score = 1.0

    infra_csproj = open("Documenta.Infrastructure/Documenta.Infrastructure.csproj", encoding="utf-8").read()
    if "Documenta.Domain" in infra_csproj or "Documenta.Web" in infra_csproj:
        score -= 0.40
        notes.append("Architecture violation: Documenta.Infrastructure references Domain or Web")

    domain_csproj = open("Documenta.Domain/Documenta.Domain.csproj", encoding="utf-8").read()
    if "Documenta.Web" in domain_csproj or "Documenta.Console" in domain_csproj:
        score -= 0.40
        notes.append("Architecture violation: Documenta.Domain references Web or Console")

    blocking_rx = re.compile(r"\.Result\b|\.Wait\(")
    todo_rx = re.compile(r"\b(TODO|FIXME|HACK)\b")
    for path in find_prod_files([".cs", ".razor"]):
        txt = open(path, encoding="utf-8").read()
        if blocking_rx.search(txt):
            score -= 0.10
            notes.append(f"Sync-over-async (.Result/.Wait) in {path}")
        if todo_rx.search(txt):
            score -= 0.05
            notes.append(f"Unresolved TODO/FIXME/HACK in {path}")

    cdn_tokens = ("https://cdn", "http://cdn", "unpkg.com", "jsdelivr", "cdnjs", "fonts.googleapis", "fonts.gstatic")
    for path in find_prod_files([".razor", ".js"]) + ["Documenta.Web/wwwroot/app.css"]:
        if not os.path.isfile(path):
            continue
        low = open(path, encoding="utf-8").read().lower()
        for tok in cdn_tokens:
            if tok in low:
                score -= 0.15
                notes.append(f"External CDN reference '{tok}' in {path}")

    return max(0.0, round(score, 4)), notes


def main():
    parser = argparse.ArgumentParser(description="DocumentaWeb Code Health Gate")
    parser.add_argument("--coverage-xml", default="", help="Path to Cobertura coverage XML")
    parser.add_argument("--min-score", type=float, default=0.95, help="Minimum composite health score (0-1)")
    parser.add_argument("--min-dim", type=float, default=0.85, help="Minimum score per dimension (0-1)")
    parser.add_argument("--min-domain-infra-cov", type=float, default=85.0, help="Min line coverage %% for Domain+Infra")
    parser.add_argument("--min-rest-cov", type=float, default=75.0, help="Min line coverage %% for Console+Web")
    parser.add_argument("--json-out", default="", help="Optional JSON report path")
    args = parser.parse_args()

    s1, n1 = score_static_hygiene()
    s2, n2 = score_file_modularity()
    s3, n3 = score_method_complexity()
    s4, n4 = score_dry_and_ui()
    s5, n5, cov_ok = score_coverage(args.coverage_xml, args.min_domain_infra_cov, args.min_rest_cov)
    s6, n6 = score_architecture_and_security()

    dims = [
        ("Static Analysis & Hygiene", 0.20, s1, n1),
        ("File Modularity", 0.20, s2, n2),
        ("Method Complexity", 0.20, s3, n3),
        ("DRY & UI Tokens", 0.15, s4, n4),
        ("Test Coverage", 0.15, s5, n5),
        ("Architecture & Security", 0.10, s6, n6),
    ]

    overall = round(sum(w * s for _, w, s, _ in dims), 4)
    print("\n=== DocumentaWeb Code Health Gate ===")
    for name, weight, score, notes in dims:
        status = "PASS" if score >= args.min_dim else "FAIL"
        print(f"  [{status}] {name:28s} (w={weight:.2f}): {score:.3f}")
        for note in notes:
            print(f"         - {note}")
    print(f"  -----------------------------------------------")
    print(f"  OVERALL CODE HEALTH SCORE: {overall:.4f} / 1.0000 (gate >= {args.min_score:.2f})")

    if args.json_out:
        with open(args.json_out, "w", encoding="utf-8") as fh:
            json.dump({
                "overall": overall,
                "minScore": args.min_score,
                "dimensions": {name: {"weight": w, "score": s, "notes": n} for name, w, s, n in dims},
            }, fh, indent=2)

    dim_ok = all(s >= args.min_dim for _, _, s, _ in dims)
    if overall < args.min_score or not dim_ok or not cov_ok:
        print(f"FAILED: Code health gate not met (overall={overall:.4f}, dim_ok={dim_ok}, cov_ok={cov_ok}).", file=sys.stderr)
        return 1

    print(f"PASSED: Code health score {overall:.4f} >= {args.min_score:.2f}!")
    return 0


if __name__ == "__main__":
    sys.exit(main())
