#!/usr/bin/env python3
"""
Validates docs/marketing/video-catalog.json and syncs it to site/data/videos.json
so the commercial marketing website's Google Vids showcase stays 100% in sync with
the engineering/marketing catalog.
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "docs" / "marketing" / "video-catalog.json"
DST = ROOT / "site" / "data" / "videos.json"
REQUIRED_LOCALES = ("es-AR", "es-CL", "pt-BR", "en")


def main() -> int:
    data = json.loads(SRC.read_text(encoding="utf-8"))
    videos = data.get("videos")
    if not isinstance(videos, list) or not videos:
        print("FAILED: video-catalog.json must contain a non-empty 'videos' list.", file=sys.stderr)
        return 1

    seen_ids: set[str] = set()
    errors: list[str] = []
    for v in videos:
        vid = v.get("id", "<missing>")
        if vid in seen_ids:
            errors.append(f"Duplicate video id: {vid}")
        seen_ids.add(vid)
        for field in ("title", "summary"):
            localized = v.get(field) or {}
            for loc in REQUIRED_LOCALES:
                if not str(localized.get(loc, "")).strip():
                    errors.append(f"{vid}.{field}.{loc} is missing or empty")
        if not str(v.get("googleVidsPrompt", "")).strip():
            errors.append(f"{vid}.googleVidsPrompt is required")
        if not isinstance(v.get("scenes"), list) or len(v["scenes"]) < 3:
            errors.append(f"{vid}.scenes must contain at least 3 storyboard scenes")

    if errors:
        print("FAILED: marketing video catalog validation errors:", file=sys.stderr)
        for e in errors:
            print(f"  - {e}", file=sys.stderr)
        return 1

    DST.parent.mkdir(parents=True, exist_ok=True)
    DST.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    published = sum(1 for v in videos if v.get("status") == "published" and v.get("embedUrl"))
    print(f"✅ Synced {len(videos)} Google Vids feature entries ({published} published) -> {DST.relative_to(ROOT)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
