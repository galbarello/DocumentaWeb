#!/usr/bin/env python3
"""
Detects whether marketing videos need to be rendered/published:
1. Any video in docs/marketing/video-catalog.json is empty (missing embedUrl or status != published).
2. Any UI/styling/locale file changed relative to origin/master (or HEAD~1).

Exit codes:
  0  -> Up to date (no refresh needed)
  10 -> Refresh needed (empty videos and/or UI changed)
"""
from __future__ import annotations

import json
import pathlib
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
CATALOG_PATH = ROOT / "docs" / "marketing" / "video-catalog.json"

UI_PREFIXES = (
    "Documenta.Web/Components/",
    "Documenta.Web/wwwroot/app.css",
    "Documenta.Web/Localization/locales/",
    "site/index.html",
    "site/app.js",
)


def find_empty_videos(catalog: dict) -> list[str]:
    return [
        v["id"]
        for v in catalog.get("videos", [])
        if not v.get("embedUrl") or v.get("status") != "published"
    ]


def is_ui_file(path: str) -> bool:
    return any(path.startswith(prefix) for prefix in UI_PREFIXES)


def changed_ui_files() -> list[str]:
    for diff_spec in ("origin/master...HEAD", "HEAD~1..HEAD"):
        res = subprocess.run(
            ["git", "diff", "--name-only", diff_spec],
            cwd=ROOT,
            capture_output=True,
            text=True,
        )
        if res.returncode == 0:
            return [ln.strip() for ln in res.stdout.splitlines() if ln.strip() and is_ui_file(ln.strip())]
    return []


def main() -> int:
    catalog = json.loads(CATALOG_PATH.read_text(encoding="utf-8"))
    empty = find_empty_videos(catalog)
    ui_files = changed_ui_files()

    if not empty and not ui_files:
        print("[MARKETING] All videos published and no UI changes detected.")
        return 0

    reasons: list[str] = []
    if empty:
        reasons.append(f"empty/unpublished={len(empty)} ({', '.join(empty[:4])}{'...' if len(empty) > 4 else ''})")
    if ui_files:
        reasons.append(f"ui_changed={len(ui_files)} ({ui_files[0]})")

    print(
        f"[MARKETING] Video refresh recommended ({'; '.join(reasons)}). "
        "Run: ./scripts/capture-and-upload-marketing.sh --auto"
    )
    return 10


if __name__ == "__main__":
    raise SystemExit(main())
