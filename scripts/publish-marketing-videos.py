#!/usr/bin/env python3
"""
Idempotently uploads rendered VID-XX.mp4 files to Google Drive Assets/VID-XX/,
shares them for embed preview, updates docs/marketing/video-catalog.json,
and runs scripts/sync-marketing-videos.py.

Usage:
  python3 scripts/publish-marketing-videos.py
  python3 scripts/publish-marketing-videos.py --video VID-01 --dry-run
"""
from __future__ import annotations

import argparse
import json
import pathlib
import re
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
CATALOG_PATH = ROOT / "docs" / "marketing" / "video-catalog.json"
MANIFEST_PATH = ROOT / "docs" / "marketing" / "screenshot-manifest.json"
DEFAULT_VIDEO_DIR = ROOT / "artifacts" / "videos"
SYNC_SCRIPT = ROOT / "scripts" / "sync-marketing-videos.py"


def _run_gdrive(args: list[str]) -> str:
    res = subprocess.run(["gdrive", *args], capture_output=True, text=True)
    if res.returncode != 0:
        raise RuntimeError(f"gdrive {' '.join(args)} failed: {(res.stderr or res.stdout).strip()}")
    return res.stdout


def _find_existing_file_id(folder_id: str, file_name: str) -> str | None:
    out = _run_gdrive(["readonly", "ls", folder_id])
    for line in out.splitlines()[2:]:
        parts = line.split(None, 2)
        if len(parts) >= 2 and file_name in line:
            return parts[0]
    return None


def upload_video_to_drive(mp4_path: pathlib.Path, folder_id: str, dry_run: bool) -> str:
    if dry_run:
        return "DRY_RUN_FILE_ID"

    existing_id = _find_existing_file_id(folder_id, mp4_path.name)
    if existing_id:
        _run_gdrive(["mutate", "update", existing_id, str(mp4_path)])
        file_id = existing_id
    else:
        out = _run_gdrive(["mutate", "upload", str(mp4_path), "--parent", folder_id, "--json"])
        try:
            data = json.loads(out)
            file_id = str(data.get("id") or data.get("file", {}).get("id") or "")
        except json.JSONDecodeError:
            m = re.search(r"([A-Za-z0-9_-]{20,})", out)
            file_id = m.group(1) if m else ""
        if not file_id:
            raise RuntimeError(f"Could not parse uploaded Drive file ID from: {out}")

    _run_gdrive(["mutate", "share", file_id, "--role", "reader", "--type", "anyone"])
    return file_id


def main() -> int:
    parser = argparse.ArgumentParser(description="Upload rendered MP4s to Google Drive and sync website.")
    parser.add_argument("--video", default=None, help="Filter single video ID (e.g. VID-01)")
    parser.add_argument("--input-dir", type=pathlib.Path, default=DEFAULT_VIDEO_DIR)
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()

    catalog = json.loads(CATALOG_PATH.read_text(encoding="utf-8"))
    manifest = json.loads(MANIFEST_PATH.read_text(encoding="utf-8"))
    folder_by_vid = {s["videoId"]: s["driveFolderId"] for s in manifest.get("shots", []) if "driveFolderId" in s}

    changed = False
    for video in catalog.get("videos", []):
        vid = video["id"]
        if args.video and vid != args.video:
            continue
        mp4 = args.input_dir / f"{vid}.mp4"
        folder_id = folder_by_vid.get(vid)
        if not folder_id:
            print(f"[SKIP] {vid}: no driveFolderId in screenshot-manifest.json")
            continue
        if not mp4.exists() and not args.dry_run:
            print(f"[SKIP] {vid}: rendered file not found at {mp4}")
            continue

        file_id = upload_video_to_drive(mp4, folder_id, args.dry_run)
        embed_url = f"https://drive.google.com/file/d/{file_id}/preview"
        video["embedUrl"] = embed_url
        video["status"] = "published"
        changed = True
        print(f"[PUBLISHED] {vid} -> {embed_url}")

    if changed and not args.dry_run:
        CATALOG_PATH.write_text(json.dumps(catalog, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        subprocess.run([sys.executable, str(SYNC_SCRIPT)], check=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
