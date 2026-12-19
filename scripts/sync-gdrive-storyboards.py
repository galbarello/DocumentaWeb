#!/usr/bin/env python3
"""
Generates individual single-video Google Docs (VID-01 .. VID-NN) from
docs/marketing/video-catalog.json + docs/marketing/google-vids-storyboards.md
and idempotently uploads/updates each Doc in its mapped Google Drive Assets/VID-XX folder
(preserving existing Google Drive file IDs/links on re-runs).

Usage:
  python3 scripts/sync-gdrive-storyboards.py
  python3 scripts/sync-gdrive-storyboards.py --video VID-01
  python3 scripts/sync-gdrive-storyboards.py --dry-run
"""
from __future__ import annotations

import argparse
import json
import pathlib
import re
import subprocess
import sys
import tempfile
import time

ROOT = pathlib.Path(__file__).resolve().parent.parent
CATALOG_PATH = ROOT / "docs" / "marketing" / "video-catalog.json"
MANIFEST_PATH = ROOT / "docs" / "marketing" / "screenshot-manifest.json"
STORYBOARDS_PATH = ROOT / "docs" / "marketing" / "google-vids-storyboards.md"
GDOC_MIME = "application/vnd.google-apps.document"


def run_gdrive(cmd: list[str], capture: bool = False) -> str:
    delays = (2.0, 4.0, 8.0, 14.0)
    for attempt in range(len(delays) + 1):
        res = subprocess.run(cmd, capture_output=True, text=True)
        if res.returncode == 0:
            return res.stdout if capture else res.stdout.strip()
        err = (res.stderr or "") + (res.stdout or "")
        if ("RATE_LIMIT_EXCEEDED" in err or "rateLimitExceeded" in err) and attempt < len(delays):
            wait_s = delays[attempt]
            print(f"  [DRIVE RETRY] rate-limited, waiting {wait_s:.0f}s before retry {attempt + 1}/{len(delays)}...")
            time.sleep(wait_s)
            continue
        raise RuntimeError(f"Command {' '.join(cmd)} failed ({res.returncode}): {err.strip()[:400]}")
    return ""


def find_existing_doc_id(folder_id: str, doc_name: str) -> str | None:
    out = run_gdrive(["gdrive", "readonly", "ls", folder_id], capture=True)
    for line in out.splitlines()[2:]:
        parts = line.split(None, 2)
        if len(parts) >= 2 and doc_name in line:
            return parts[0]
    return None


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--video", default=None, help="Optional filter, e.g. VID-01")
    parser.add_argument("--dry-run", action="store_true", help="Render docs and print actions without calling gdrive")
    args = parser.parse_args()

    catalog = json.loads(CATALOG_PATH.read_text(encoding="utf-8"))
    manifest = json.loads(MANIFEST_PATH.read_text(encoding="utf-8"))
    storyboards_md = STORYBOARDS_PATH.read_text(encoding="utf-8")

    folder_by_vid: dict[str, str] = {}
    shots_by_vid: dict[str, list[str]] = {}
    for shot in manifest.get("shots", []):
        vid = shot["videoId"]
        folder_by_vid[vid] = shot["driveFolderId"]
        shots_by_vid.setdefault(vid, []).append(shot["fileName"])

    sections: dict[str, str] = {}
    parts = re.split(r"(?m)^## `(VID-\d+)`", storyboards_md)
    for i in range(1, len(parts), 2):
        sections[parts[i]] = "## `" + parts[i] + "`" + parts[i + 1].strip()

    videos = catalog.get("videos", [])
    if args.video:
        videos = [v for v in videos if args.video.upper() in v["id"].upper()]
    if not videos:
        print(f"❌ No videos matched filter '{args.video}'.", file=sys.stderr)
        return 1

    with tempfile.TemporaryDirectory() as tmp:
        tmp_dir = pathlib.Path(tmp)
        for v in videos:
            vid = v["id"]
            fid = folder_by_vid.get(vid)
            if not fid:
                print(f"  [SKIP] {vid}: no driveFolderId in docs/marketing/screenshot-manifest.json")
                continue

            title_es = v["title"]["es-AR"]
            title_en = v["title"]["en"]
            shots = shots_by_vid.get(vid, [])

            doc_lines = [
                f"# {vid} — {title_es}",
                "",
                f"**English Title:** {title_en}",
                f"**Target Persona:** {v['persona']} | **Duration:** {v['durationSeconds']}s | **Priority:** {v['priority']}",
                f"**Summary (ES-AR):** {v['summary']['es-AR']}",
                f"**Summary (EN):** {v['summary']['en']}",
                "",
                "## Attached Visual Assets in This Folder",
                *[f"- `{s}`" for s in shots],
                f"- Brand Asset: `{v['thumbnail'].split('/')[-1]}` (in `Brand Assets/`)",
                "",
                "## Scene-by-Scene Breakdown",
                *[f"- **{sc['time']}** — {sc['shot']} | On-screen callout: *{sc['callout']}*" for sc in v["scenes"]],
                "",
                "## Voiceover Script & Google Vids Prompt",
                sections.get(vid, v["googleVidsPrompt"]),
                "",
            ]

            doc_name = f"{vid} - Storyboard & Script.md"
            doc_path = tmp_dir / doc_name
            doc_path.write_text("\n".join(doc_lines), encoding="utf-8")

            if args.dry_run:
                print(f"  [DRY-RUN] {vid} -> '{doc_name}' ({len(doc_lines)} lines) -> Drive folder {fid}")
                continue

            existing_id = find_existing_doc_id(fid, doc_name)
            time.sleep(0.5)
            if existing_id:
                run_gdrive(["gdrive", "mutate", "update", existing_id, str(doc_path), "--mime-type", GDOC_MIME])
                print(f"  [DRIVE UPDATE] {vid} -> updated existing Google Doc {existing_id}")
            else:
                out = run_gdrive(["gdrive", "mutate", "upload", str(doc_path), "--mime-type", GDOC_MIME, "--parent", fid])
                print(f"  [DRIVE UPLOAD] {vid} -> {out}")
            time.sleep(0.9)

    print(f"✅ Synced {len(videos)} single-video Google Vids brief(s){' (dry-run)' if args.dry_run else ' to Google Drive'}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
