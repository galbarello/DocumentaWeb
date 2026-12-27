# Implementation Plan: Zero-Touch Video Creation, Upload & Site Sync Pipeline

## Goal Description
DocumentaWeb already automates **1920×1080 / 390×844 product screenshot capture** (`scripts/capture-and-upload-marketing.sh`), **per-video Google Doc storyboards** (`scripts/sync-gdrive-storyboards.py`), and **website gallery sync** (`scripts/sync-marketing-videos.py`). However, **Google Vids does not have an official public REST API** for programmatic video creation or rendering, which leaves video assembly as a manual bottleneck whenever the app changes.

This plan delivers a **100% zero-touch, `$0.00` video pipeline** that automatically renders `VID-01.mp4`–`VID-08.mp4` from live app screenshots/recordings + `video-catalog.json`, generates localized voiceover, uploads/updates the MP4s in Google Drive, and publishes them directly to `site/data/videos.json`.

---

## User Review Required
> [!IMPORTANT]
> **Why `FFmpeg + Local TTS` Instead of Headless Google Vids UI Automation:**
> Because Google Vids has **no official REST API** (`application/vnd.google-apps.vid`), driving `vids.new` via browser macros breaks on UI updates and cannot run unattended without an active Google login.
>
> **Recommended Architecture (Option A):** Render deterministic `1920×1080` MP4s locally (`$0.00` via Python + `FFmpeg` + `edge-tts`/`piper`) and upload them to the existing `Assets/VID-XX/` Google Drive folders (updating existing Drive file IDs in-place). You still keep the `VID-XX - Storyboard & Script` Google Docs in Drive if you ever want to open one in Google Vids for manual polish.

---

## Pipeline Architecture

```mermaid
flowchart LR
    APP["Ephemeral Docker Stack<br/>(capture-and-upload-marketing.sh)"] --> PNG["1920×1080 Screenshots<br/>(VID-01 .. VID-08)"]
    CAT["docs/marketing/video-catalog.json<br/>(scenes, callouts, titles)"] --> TTS["Local / Free TTS<br/>(es-AR, es-CL, pt-BR, en)"]
    PNG --> RENDER["scripts/render-marketing-videos.py<br/>(FFmpeg Ken Burns + Callouts + CTA)"]
    TTS --> RENDER
    RENDER --> MP4["artifacts/videos/VID-XX.mp4"]
    MP4 --> DRIVE["Google Drive Assets/VID-XX/<br/>(idempotent upload + share link)"]
    DRIVE --> SYNC["scripts/sync-marketing-videos.py<br/>(updates video-catalog.json & site/data/videos.json)"]
```

---

## Proposed Changes

### 1. Deterministic Video Renderer (`scripts/render-marketing-videos.py`)
#### [NEW] `scripts/render-marketing-videos.py`
- Reads `docs/marketing/video-catalog.json` + `docs/marketing/screenshot-manifest.json`.
- For each video (`VID-01`..`VID-08`, or filtered via `--video VID-01 --locale es-AR`):
  1. **Voiceover Generation:** Uses `edge-tts` (free neural voices: `es-AR-TomasNeural`, `es-CL-CatalinaNeural`, `pt-BR-AntonioNeural`, `en-US-AndrewNeural`) or offline `piper` fallback (`--tts-mode edge|piper|silent`) to generate per-scene narration WAV/MP3s from `scenes[].callout` + `summary`.
  2. **Scene Compositing (`ffmpeg`):**
     - Creates smooth `1920×1080` 30fps segments from the captured screenshots + `assets/hero-gatepass.jpg` / `assets/workflow-ai-whatsapp.jpg` with subtle Ken Burns zoom, dark-tech lower-third callout overlays (`drawtext`), and intro/CTA title cards (`$199/mo · Zero Supplier Tax`).
     - Concatenates scenes with crossfades and mixes the narration track (`aac` 192kbps) into `VID-XX.mp4`.
- Supports `--dry-run` (prints FFmpeg filtergraph & scene timings without rendering).

---

### 2. Idempotent Drive Upload & Catalog Auto-Publish (`scripts/publish-marketing-videos.py`)
#### [NEW] `scripts/publish-marketing-videos.py`
- Uploads `VID-XX.mp4` into the mapped Google Drive folder (`Documenta GatePass Marketing / Assets / VID-XX/`) using the same idempotent `gdrive` update-in-place pattern as `sync-gdrive-storyboards.py` (preserving existing file IDs).
- Ensures the file is shareable (`anyone with link: reader`) and writes the Drive preview `embedUrl` (`https://drive.google.com/file/d/<FILE_ID>/preview`) + `"status": "published"` into `docs/marketing/video-catalog.json`.
- Calls `scripts/sync-marketing-videos.py` so `site/data/videos.json` updates automatically.

---

### 3. One-Command Orchestrator (`scripts/capture-and-upload-marketing.sh`)
#### [MODIFY] `scripts/capture-and-upload-marketing.sh`
- Add `--render-videos` and `--publish-videos` flags so a single command:
  1. Boots ephemeral stack & seeds realistic data
  2. Captures `1920×1080` + `390×844` screenshots
  3. Renders `VID-01.mp4`–`VID-08.mp4`
  4. Uploads PNGs, Storyboard Docs, and MP4s to Google Drive
  5. Syncs `site/data/videos.json`.

---

### 4. Containerized Tooling (`profiles: [tools]`)
#### [NEW] `site/Dockerfile.video-studio` & [MODIFY] `compose.marketing.yaml`
- Package `python:3.12-slim` + `ffmpeg` + `fonts-dejavu-core` + `edge-tts` into a dedicated `video-studio` service under `profiles: [tools]` in `compose.marketing.yaml` (mounting `./docs`, `./site`, and `./scripts`).
- Keeps `ffmpeg` and TTS dependencies out of the chiseled production `Documenta.Web` image while ensuring **zero host installs** on macOS, Linux, or CI runners:
  ```bash
  docker compose -f compose.marketing.yaml --profile tools run --rm video-studio --video VID-01
  ```

---

## Verification Plan

### Automated Tests
1. **Unit / Dry-Run Tests (`scripts/test_render_videos.py`):**
   - Verify scene timing calculation, FFmpeg command assembly, and `video-catalog.json` / `site/data/videos.json` round-trip in `--dry-run` / `--tts-mode silent` mode without requiring Drive credentials.
2. **Smoke Render:**
   - Render `VID-01` locally (`python3 scripts/render-marketing-videos.py --video VID-01 --tts-mode silent`) and verify valid `1920×1080` H.264 MP4 output via `ffprobe`.
3. **Full Repo Gate:**
   - `./scripts/ci-local.sh --quiet --report-github`.
