# ADR-0028: Commercial Marketing Website & Repeatable Google Vids Production Process

- **Status:** Accepted
- **Date:** 2026-12-19

## Context

Documenta GatePass now delivers 6+ production-grade compliance pillars (Offline ES256 QR, Live Muster, WhatsApp Media Ingestor, Zero-Token Statutory OCR + BYOAI, ERP Payment Clearance, LATAM Country Packs, Equipment Checklists, and SHA-256 Audit Trails), but lacked both a repeatable product-marketing video workflow for **Google Vids** and a dedicated commercial website to promote and sell the platform across Argentina, Chile, Brazil, and global industrial markets.

## Decision

1. **Repeatable Google Vids Production System (`docs/marketing/` + `scripts/sync-marketing-videos.py`):**
   - `docs/marketing/video-catalog.json` serves as the structured source of truth for feature showcase videos (`VID-01` through `VID-08`), storing pluricentric metadata (`es-AR`, `es-CL`, `pt-BR`, `en`), target personas, Google Vids *"Help me create"* prompts, scene-by-scene shot lists, and embed URLs.
   - `docs/marketing/google-vids-process.md` and `docs/marketing/google-vids-storyboards.md` document the 6-step recording, Google Vids assembly, voiceover, localization, and publishing SOP.
   - `scripts/sync-marketing-videos.py` validates locale/schema parity and syncs `docs/marketing/video-catalog.json` → `site/data/videos.json` automatically.
2. **Zero-Build Static Commercial Website (`site/` + `compose.marketing.yaml`):**
   - Pure HTML5 + modern CSS + vanilla JS with zero Node/bundler dependencies, deployable at `$0/mo` on Cloudflare Pages / GitHub Pages or self-hosted via unprivileged read-only `nginxinc/nginx-unprivileged:1.27-alpine` (`compose.marketing.yaml`).
   - Pluricentric switcher defaulting to `es-AR` (Rioplatense voseo) with live `es-CL`, `pt-BR`, and `en` support, bespoke editorial visuals (`site/assets/*.jpg`), interactive ES256 QR Gate Scanner simulator, LATAM Country Pack explorer, interactive ROI calculator, Monthly/Annual pricing toggle, Demo modal, and live Google Vids showcase gallery.

## Alternatives Considered

- **Next.js / Astro Marketing Site:** Rejected to avoid introducing a second Node.js build/audit toolchain and recurring dependency churn for a solopreneur static site.
- **Serving Marketing Copy Inside `Documenta.Web` Blazor App:** Rejected so the public commercial site stays completely decoupled from the authenticated application runtime, supports edge CDN caching at `$0/mo`, and keeps zero impact on Blazor container memory/throughput.

## Consequences

### Positive
- Every newly delivered product phase can ship a new Google Vids entry in `docs/marketing/video-catalog.json`, run `python3 scripts/sync-marketing-videos.py`, and publish straight to the website without editing HTML.
- Website deploys anywhere static files are hosted at `$0/mo` with sub-second load times and zero external CDN trackers.

### Trade-offs & Follow-ups
- Demo form currently confirms locally on the client; connect the form `action` to a webhook / Resend / CRM endpoint (or Formspree / Cloudflare Worker) when custom domain DNS goes live.
