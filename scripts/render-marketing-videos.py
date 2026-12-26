#!/usr/bin/env python3
"""
Zero-touch deterministic video renderer for Documenta GatePass marketing videos.
Combines captured screenshots + brand visuals + video-catalog.json scenes + optional TTS
into 1920x1080 H.264 MP4s via FFmpeg.

Usage:
  python3 scripts/render-marketing-videos.py --video VID-01 --tts-mode edge
  python3 scripts/render-marketing-videos.py --tts-mode silent --dry-run
"""
from __future__ import annotations

import argparse
import asyncio
import json
import pathlib
import shutil
import subprocess
import tempfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
CATALOG_PATH = ROOT / "docs" / "marketing" / "video-catalog.json"
MANIFEST_PATH = ROOT / "docs" / "marketing" / "screenshot-manifest.json"
DEFAULT_SHOTS_DIR = ROOT / "docs" / "marketing" / "captures"
DEFAULT_OUT_DIR = ROOT / "artifacts" / "videos"
FALLBACK_HERO = ROOT / "site" / "assets" / "hero-gatepass.jpg"

VOICE_MAP = {
    "es-AR": "es-AR-TomasNeural",
    "es-CL": "es-CL-CatalinaNeural",
    "pt-BR": "pt-BR-AntonioNeural",
    "en": "en-US-AndrewNeural",
}


def parse_scene_duration(time_range: str, default_seconds: float = 10.0) -> float:
    parts = (time_range or "").split("-")
    if len(parts) != 2:
        return default_seconds
    try:
        def to_sec(token: str) -> float:
            segs = [float(x) for x in token.strip().split(":")]
            return segs[0] * 60.0 + segs[1] if len(segs) == 2 else segs[0]

        dur = to_sec(parts[1]) - to_sec(parts[0])
        return max(3.0, dur)
    except ValueError:
        return default_seconds


def resolve_video_images(video_id: str, manifest: dict, shots_dir: pathlib.Path, video_entry: dict) -> list[pathlib.Path]:
    candidates: list[pathlib.Path] = []
    for shot in manifest.get("shots", []):
        if shot.get("videoId") == video_id:
            p = shots_dir / video_id / shot["fileName"]
            if p.exists() and p not in candidates:
                candidates.append(p)
    vid_dir = shots_dir / video_id
    if vid_dir.exists():
        for p in sorted(vid_dir.glob("*.png")):
            if p not in candidates:
                candidates.append(p)
    thumb = video_entry.get("thumbnail")
    if not candidates and thumb:
        tp = ROOT / "site" / thumb
        if tp.exists():
            candidates.append(tp)
    if not candidates and FALLBACK_HERO.exists():
        candidates.append(FALLBACK_HERO)
    return candidates


def _escape_drawtext(text: str) -> str:
    return (
        text.replace("\\", "\\\\")
        .replace(":", "\\:")
        .replace("'", "\\'")
        .replace("%", "\\%")
    )


async def _synth_edge_tts(text: str, voice: str, out_mp3: pathlib.Path) -> None:
    import edge_tts  # type: ignore

    comm = edge_tts.Communicate(text, voice)
    await comm.save(str(out_mp3))


def synthesize_audio(text: str, locale: str, tts_mode: str, out_audio: pathlib.Path) -> pathlib.Path | None:
    if tts_mode == "silent" or not text.strip():
        return None
    if tts_mode == "edge":
        voice = VOICE_MAP.get(locale, VOICE_MAP["es-AR"])
        asyncio.run(_synth_edge_tts(text, voice, out_audio))
        return out_audio
    if tts_mode == "piper":
        piper_bin = shutil.which("piper")
        if not piper_bin:
            raise RuntimeError("piper binary not found in PATH.")
        subprocess.run([piper_bin, "--output_file", str(out_audio)], input=text, text=True, check=True)
        return out_audio
    raise ValueError(f"Unsupported tts-mode: {tts_mode}")


def build_scene_ffmpeg_cmd(
    image_path: pathlib.Path,
    duration: float,
    callout: str,
    out_segment: pathlib.Path,
) -> list[str]:
    safe_text = _escape_drawtext(callout[:110])
    frames = max(90, int(duration * 30))
    vf = (
        "scale=1920:1080:force_original_aspect_ratio=decrease,"
        "pad=1920:1080:(ow-iw)/2:(oh-ih)/2:color=#0d1117,"
        f"zoompan=z='min(zoom+0.0004,1.06)':x='iw/2-(iw/zoom/2)':y='ih/2-(ih/zoom/2)':d={frames}:s=1920x1080:fps=30,"
        "format=yuv420p,"
        f"drawbox=x=60:y=920:w=1800:h=100:color=black@0.72:t=fill,"
        f"drawtext=text='{safe_text}':fontcolor=white:fontsize=34:x=96:y=954"
    )
    return [
        "ffmpeg", "-y",
        "-i", str(image_path),
        "-vf", vf,
        "-t", f"{duration:.2f}",
        "-r", "30", "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p",
        str(out_segment),
    ]


def render_video(
    video: dict,
    manifest: dict,
    shots_dir: pathlib.Path,
    out_dir: pathlib.Path,
    locale: str,
    tts_mode: str,
    dry_run: bool,
) -> pathlib.Path:
    vid = video["id"]
    out_dir.mkdir(parents=True, exist_ok=True)
    final_mp4 = out_dir / f"{vid}.mp4"
    scenes = video.get("scenes", [])
    images = resolve_video_images(vid, manifest, shots_dir, video)
    if not images:
        raise RuntimeError(f"No images available to render {vid}.")

    if dry_run:
        total_dur = sum(parse_scene_duration(s.get("time", "")) for s in scenes)
        print(f"[DRY-RUN] {vid}: {len(scenes)} scenes, {total_dur:.1f}s, {len(images)} image(s) -> {final_mp4}")
        return final_mp4

    if not shutil.which("ffmpeg"):
        raise RuntimeError("ffmpeg not found. Run inside video-studio container or install ffmpeg.")

    with tempfile.TemporaryDirectory(prefix=f"render-{vid}-") as tmp:
        tmp_dir = pathlib.Path(tmp)
        segments: list[pathlib.Path] = []
        for idx, scene in enumerate(scenes):
            dur = parse_scene_duration(scene.get("time", ""))
            img = images[idx % len(images)]
            seg_path = tmp_dir / f"seg-{idx:02d}.mp4"
            cmd = build_scene_ffmpeg_cmd(img, dur, scene.get("callout", ""), seg_path)
            subprocess.run(cmd, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
            segments.append(seg_path)

        concat_txt = tmp_dir / "concat.txt"
        concat_txt.write_text("\n".join(f"file '{s}'" for s in segments) + "\n", encoding="utf-8")
        silent_mp4 = tmp_dir / "silent.mp4"
        subprocess.run(
            ["ffmpeg", "-y", "-f", "concat", "-safe", "0", "-i", str(concat_txt), "-c", "copy", str(silent_mp4)],
            check=True, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE,
        )

        narration = " ".join(
            [video.get("summary", {}).get(locale, video.get("summary", {}).get("en", ""))]
            + [s.get("callout", "") for s in scenes]
        )
        audio_path = synthesize_audio(narration, locale, tts_mode, tmp_dir / "narration.mp3")
        if audio_path and audio_path.exists():
            subprocess.run(
                [
                    "ffmpeg", "-y", "-i", str(silent_mp4), "-i", str(audio_path),
                    "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-shortest", str(final_mp4),
                ],
                check=True, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE,
            )
        else:
            shutil.copy2(silent_mp4, final_mp4)

    print(f"Rendered {final_mp4}")
    return final_mp4


def main() -> int:
    parser = argparse.ArgumentParser(description="Render marketing MP4 videos from screenshots + catalog.")
    parser.add_argument("--video", default=None, help="Filter single video ID (e.g. VID-01)")
    parser.add_argument("--locale", default="es-AR", help="Narration locale (es-AR, es-CL, pt-BR, en)")
    parser.add_argument("--tts-mode", default="edge", choices=["edge", "piper", "silent"], help="TTS backend")
    parser.add_argument("--shots-dir", type=pathlib.Path, default=DEFAULT_SHOTS_DIR)
    parser.add_argument("--output-dir", type=pathlib.Path, default=DEFAULT_OUT_DIR)
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()

    catalog = json.loads(CATALOG_PATH.read_text(encoding="utf-8"))
    manifest = json.loads(MANIFEST_PATH.read_text(encoding="utf-8"))
    videos = [v for v in catalog.get("videos", []) if not args.video or v["id"] == args.video]
    if not videos:
        raise SystemExit(f"No matching videos for filter '{args.video}'.")

    for v in videos:
        render_video(v, manifest, args.shots_dir, args.output_dir, args.locale, args.tts_mode, args.dry_run)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
