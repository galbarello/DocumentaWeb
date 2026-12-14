#!/usr/bin/env python3
"""
DocumentaWeb Token-Compact Context Digest Generator.

Emits a dense (< 4 KB per section) cheat-sheet of exact C# CQRS Command constructors,
ReadStore interfaces, AI Pre-Verification records, and HTTP API endpoints so coding
agents and subagents do not spend 20k+ tokens reading 400-1,200 line files just to
check constructor parameter names or routes.

Usage:
  python3 scripts/context-digest.py                     # concise overview of all sections
  python3 scripts/context-digest.py --section commands  # exact Command & View signatures
  python3 scripts/context-digest.py --section readstore # IGatePassReadStore & IDocumentReadStore
  python3 scripts/context-digest.py --section endpoints # all Minimal API routes
  python3 scripts/context-digest.py --section ai        # BYOAI & Pre-Verification records
"""
from __future__ import annotations

import argparse
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent


def collapse_ws(text: str) -> str:
    return re.sub(r"\s+", " ", text).strip()


def extract_primary_constructors(path: pathlib.Path, suffix_filter: str | None = None) -> list[str]:
    if not path.exists():
        return []
    src = path.read_text(encoding="utf-8")
    pattern = re.compile(
        r"public\s+sealed\s+(?:class|record)\s+(\w+)\s*\(([^)]*)\)",
        re.MULTILINE | re.DOTALL,
    )
    items: list[str] = []
    for match in pattern.finditer(src):
        name, raw_params = match.group(1), match.group(2)
        if suffix_filter and not name.endswith(suffix_filter):
            continue
        params = [collapse_ws(p) for p in raw_params.split(",") if p.strip()]
        compact_params = ", ".join(params)
        items.append(f"- {name}({compact_params})")
    return items


def extract_interface_methods(path: pathlib.Path) -> list[str]:
    if not path.exists():
        return []
    src = path.read_text(encoding="utf-8")
    blocks = re.findall(r"public\s+interface\s+(\w+)[^{]*\{([^}]*)\}", src, re.DOTALL)
    out: list[str] = []
    for iface, body in blocks:
        out.append(f"[{iface}]")
        for stmt in body.split(";"):
            line = collapse_ws(stmt)
            if line and not line.startswith("//") and "(" in line:
                out.append(f"  - {line};")
    return out


def extract_endpoints(web_dir: pathlib.Path) -> list[str]:
    route_re = re.compile(r'(\w+)\.Map(Get|Post|Put|Delete)\(\s*"([^"]+)"')
    group_re = re.compile(r'var\s+(\w+)\s*=\s*\w+\.MapGroup\(\s*"([^"]+)"\)')
    routes: list[str] = []
    for cs in sorted(web_dir.glob("*Endpoints*.cs")):
        src = cs.read_text(encoding="utf-8")
        groups = {"apiV1": "/api/v1", "app": ""}
        for g_var, g_prefix in group_re.findall(src):
            base = "/api/v1" if not g_prefix.startswith("/api") else ""
            groups[g_var] = f"{base}{g_prefix}"
        for target, verb, sub in route_re.findall(src):
            prefix = groups.get(target, f"<{target}>")
            routes.append(f"- {verb.upper():6s} {prefix}{sub}  ({cs.name})")
    return routes


def build_digest(section: str) -> str:
    lines: list[str] = ["# DocumentaWeb Compact Signature Digest"]

    if section in ("all", "commands"):
        lines.append("\n## GatePass CQRS Commands (Documenta.Domain/GatePass/GatePassCommands.cs)")
        cmds = extract_primary_constructors(ROOT / "Documenta.Domain/GatePass/GatePassCommands.cs", "Command")
        lines.extend(cmds if section == "commands" else cmds[:18] + ([f"  ... ({len(cmds)} total; use --section commands for all)"] if len(cmds) > 18 else []))

    if section in ("all", "readstore"):
        lines.append("\n## ReadStore Interfaces")
        for rel in [
            "Documenta.Domain/GatePass/GatePassViews.cs",
            "Documenta.Domain/ReadModels/IDocumentReadStore.cs",
        ]:
            lines.extend(extract_interface_methods(ROOT / rel))

    if section in ("all", "ai"):
        lines.append("\n## BYOAI & Pre-Verification Records")
        for rel in [
            "Documenta.Domain/GatePass/DocumentPreVerification.cs",
            "Documenta.Domain/GatePass/AiProviderConfig.cs",
            "Documenta.Web/Ai/AiPreVerificationOptions.cs",
            "Documenta.Web/Ai/AiTokenOptimizer.cs",
        ]:
            lines.extend(extract_primary_constructors(ROOT / rel))

    if section in ("all", "endpoints"):
        lines.append("\n## Minimal API Endpoints (Documenta.Web/*Endpoints*.cs)")
        eps = extract_endpoints(ROOT / "Documenta.Web")
        lines.extend(eps if section == "endpoints" else eps[:24] + ([f"  ... ({len(eps)} total; use --section endpoints for all)"] if len(eps) > 24 else []))

    return "\n".join(lines) + "\n"


def main() -> int:
    parser = argparse.ArgumentParser(description="Emit compact DocumentaWeb symbol digest.")
    parser.add_argument(
        "--section",
        choices=["all", "commands", "readstore", "endpoints", "ai"],
        default="all",
        help="Digest section to print.",
    )
    args = parser.parse_args()
    sys.stdout.write(build_digest(args.section))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
