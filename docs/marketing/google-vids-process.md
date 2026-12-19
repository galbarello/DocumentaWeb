# Google Vids Marketing Production Process — Documenta GatePass

- **Status:** Active Process (Synced with [PRD v3.0](../PRD.md) & [ADR-0028](../adr/0028-marketing-site-and-google-vids-process.md))
- **Primary Tool:** **Google Vids** (Google Workspace) + **Google Drive** asset folders
- **Target Languages:** `es-AR` (Rioplatense launch lead), `es-CL` (Chile), `pt-BR` (Brazil), `en` (Global)
- **Catalog Source of Truth:** [video-catalog.json](video-catalog.json) · [google-vids-storyboards.md](google-vids-storyboards.md)

---

## 1. End-to-End Repeatable Production Pipeline

Every time a new product phase merges to `master`, add or update its entry in [video-catalog.json](video-catalog.json) and follow this 6-step loop (~45–60 minutes per 60–90s feature video):

```mermaid
flowchart LR
    S1["1. Feature Intake<br/>(docs/PRD.md + ADRs)"] --> S2["2. Register Entry<br/>(docs/marketing/video-catalog.json)"]
    S2 --> S3["3. Capture Clean UI Clips<br/>(docker compose up + 1080p)"]
    S3 --> S4["4. Build in Google Vids<br/>(Help me create + Drive clips + AI Voiceover)"]
    S4 --> S5["5. Localize Variants<br/>(ES-AR -> ES-CL / PT-BR / EN)"]
    S5 --> S6["6. Publish & Sync Site<br/>(python3 scripts/sync-marketing-videos.py)"]
```

### Step 1 — Feature Intake & Angle Selection
- Pick 1 concrete buyer pain point per video (never cram 5 features into a 60-second clip).
- Map each video to a target persona: **HSE / Safety Director**, **Plant Operations / Gate Manager**, **AP / Finance Controller**, **Contractor Owner**, or **IT / Security Architect**.
- Keep lengths tight: **60–90 seconds** for feature spotlights, **90–120 seconds** for the flagship hero pitch (`VID-01`).

### Step 2 — Capture Clean 1080p Product Screenshots & Clips
1. **Automated Screenshot Capture + Google Drive Upload (2 Commands):**
   ```bash
   # Step A: Boot ephemeral stack, seed AR/CL GatePass data, sign in as admin, and capture all 11 PNGs via Chrome CDP
   ./scripts/capture-and-upload-marketing.sh --no-build
   # Optional flags: --locale es-CL|pt-BR|en  --theme light|dark  --video VID-06

   # Step B: Upload new PNGs (or update existing ones in-place) to Google Drive Assets/VID-01..VID-08
   python3 scripts/capture-marketing-screenshots.py --upload-only
   # Pass --skip-existing to resume after any transient rate limit
   ```
   - **Live Google Drive Workspace:** https://drive.google.com/drive/folders/1vCr5pM_GnNgqfyE47UKpuXki-WSFo1om
   - Shot definitions and Drive folder IDs live in [screenshot-manifest.json](screenshot-manifest.json).
2. **Optional Live Motion Clips (`docker compose up`):**
   - For short 5–15s interaction clips, open `http://localhost:8080` at **1920×1080 (`16:9`)** in Dark Mode (`/set-language?lang=es-AR`), record with macOS QuickTime / Screen Studio / OBS, and drop them into the same `Assets/VID-XX/` folder.

### Step 3 — Generate the Draft in Google Vids
1. Sync the individual per-video Google Docs into each `Assets/VID-XX/` Drive folder whenever scripts or features change:
   ```bash
   python3 scripts/sync-gdrive-storyboards.py
   ```
2. Open **Google Vids** (`vids.new`), keep **`Horizontal`** (`16:9`) selected, and choose **`Documentos...`** (converting a single Doc into a video) — or **`Crear vídeos...`** to start from a prompt + images.
3. Select **`VID-XX - Storyboard & Script`** inside `Documenta GatePass Marketing / Assets / VID-XX/`.
4. Replace stock placeholders with your captured PNGs from `Assets/<VID-ID>/` and the brand visuals from `Brand Assets/`.
4. Apply the **Documenta Brand Kit**:
   - Background: `#070b14` (Obsidian Slate) / `#0f172a` (Slate 900)
   - Primary Accent: `#6366f1` (Indigo)
   - Positive / Granted Accent: `#10b981` (Emerald)
   - Warning / Hold Accent: `#f59e0b` (Amber) · Denied: `#ef4444` (Red)
   - Font: Clean geometric sans-serif (`Inter` / `Plus Jakarta Sans` / `Montserrat`).

### Step 4 — Voiceover, Teleprompter & Captions
- Use Google Vids **AI Voiceover** (for rapid first drafts and `EN`/`PT-BR`/`ES` localization) or the built-in **Read-Along Teleprompter** for founder-narrated `es-AR` demos.
- Always enable **high-contrast burned-in captions** (70%+ of LinkedIn & WhatsApp B2B viewers watch muted).

### Step 5 — Multi-Locale Rollout (`ES-AR` → `ES-CL` / `PT-BR` / `EN`)
- Duplicate the approved `es-AR` Google Vids file inside `Assets/<VID-ID>/` as `<VID-ID>-es-CL`, `<VID-ID>-pt-BR`, and `<VID-ID>-en`.
- Swap on-screen title cards + voiceover script (keeping the exact same product timing & transitions).

### Step 6 — Export, Publish & Sync to the Marketing Website
1. Export `1080p MP4` from Google Vids (for LinkedIn, WhatsApp sales follow-ups, and YouTube Unlisted/Public embed) or copy the Google Drive / YouTube embed URL.
2. Set `"status": "published"` and `"embedUrl": "https://..."` on that entry in [video-catalog.json](video-catalog.json).
3. Run the deterministic sync script so the marketing site's Video Showcase gallery updates automatically:
   ```bash
   python3 scripts/sync-marketing-videos.py
   ```
4. Commit the updated `video-catalog.json` + `site/data/videos.json` on a feature branch and open a PR.

---

## 2. Publishing & Distribution Matrix

| Channel | Format | Cadence | Primary Videos |
|---|---|---|---|
| **Marketing Website (`site/`)** | Embedded `16:9` player + interactive storyboard fallback | Updated every phase | `VID-01` through `VID-08` |
| **LinkedIn Outbound / Organic** | Native `1080p` MP4 with burned-in captions | 2 videos / week | `VID-01`, `VID-02`, `VID-03`, `VID-05` |
| **WhatsApp Sales Follow-Ups** | Compressed `< 15 MB` MP4 (`60s` max) | Sent immediately after discovery call | `VID-03`, `VID-04`, `VID-06` |
| **Enterprise IT / Security Review** | Unlisted Drive / YouTube link in proposal PDF | On enterprise RFP | `VID-07`, `VID-08` |
