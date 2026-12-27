# Implementation Plan: Mobile PWA Install Process (All Use Cases)

## Goal Description
Documenta GatePass already ships an offline-capable PWA shell (`manifest.webmanifest`, `service-worker.js`, Web Crypto ES256 verification, and IndexedDB sync queue per `ADR-0012`). However, **actual mobile installation** currently relies on users knowing browser menus, lacks iOS/Android PNG icons, and has no role-aware install or post-install offline warm-up flow.

This plan delivers a complete, zero-CDN **Mobile Install Process** covering all 4 field personas across **Android (Chrome/Edge)**, **iOS (Safari)**, and **Shared Gate Kiosks ("Garita-in-a-Box")**.

---

## Use Cases & User Journeys

| # | Persona / Use Case | Primary Entry Route | Mobile Install Trigger | Post-Install Readiness |
|---|---|---|---|---|
| **1** | **Gate Controller (*Portería / Garita*)** | `/gate/scan` | Persistent **"Install Gate Scanner"** banner on first visit + header button | Auto-warms tenant `JWKS` (`/.well-known/gate-jwks/{tid}`), revocations cache, and tests camera permission |
| **2** | **Contractor / Solo Worker (*Mi Credencial*)** | `/invite/{token}` or `/contractor/wallet` (often opened inside WhatsApp in-app browser) | **"Save Badge to Home Screen"** card after redeeming invite or viewing QR badge + **"Open in Safari/Chrome"** hint if inside WhatsApp WebView | Caches worker/equipment SVG/PNG QR badge + `/contractor/wallet` shell for 0-signal gate entry |
| **3** | **Host Admin & Reviewer (*Aprobación en Terreno*)** | `/host/reviews` & `/host/contractors` | Subtle install chip in top bar / NavMenu (`"Install App"`) | Instant home-screen launch to 72h Emergency Waiver queue & Live On-Site Muster list |
| **4** | **Shared Gate Tablet (*Garita-in-a-Box* Kiosk)** | `/gate/scan?kiosk=1` | Android Chrome **"Add to Home Screen"** / Managed Chrome Kiosk (`display: standalone`) + admin setup checklist | Operator sign-out clears user JWT **without** wiping the tenant's offline JWKS / IndexedDB queue |

---

## User Review Required
> [!IMPORTANT]
> **In-App Browser (WhatsApp / Meta WebView) Handling:**
> On iOS and Android, opening a portal link directly inside **WhatsApp's in-app browser** hides `beforeinstallprompt` and "Add to Home Screen". The install banner will detect embedded WebViews (`FBAN`/`FBAV`/`WhatsApp`/iOS `WKWebView`) and show a localized 1-tap **"Copy link & open in Chrome/Safari"** prompt so contractors can install cleanly.

> [!NOTE]
> **Zero External Dependencies / Zero App-Store Gatekeeping:**
> Keeping this 100% standard PWA (no Play Store APK / Apple Developer binary wrapper required for Wave 1–2) allows instant deployment for self-hosted/air-gapped customers (`ADR-0004`). Android TWA (`Bubblewrap`) remains an optional Phase L4 wrapper if Play Store distribution is desired later.

---

## Proposed Changes

### 1. PWA Manifest, Icons & iOS Meta Tags
#### [NEW] `Documenta.Web/wwwroot/icons/icon-192.png`, `icon-512.png`, `apple-touch-icon.png` (180×180)
- Generate crisp raster PNGs from `gatepass-icon.svg` (standard + maskable padding) so Android Chrome A2HS and iOS Safari Home Screen icons render cleanly without taking a page screenshot.

#### [MODIFY] `Documenta.Web/wwwroot/manifest.webmanifest`
- Add `192x192` and `512x512` PNG icon entries (`purpose: "any"` and `"maskable"`).
- Add `id: "/"` and `shortcuts` for all 3 primary mobile roles:
  - `Gate Scanner` → `/gate/scan`
  - `Contractor Wallet` → `/contractor/wallet`
  - `Host Reviews` → `/host/reviews`

#### [MODIFY] `Documenta.Web/Components/App.razor`
- Add `<link rel="apple-touch-icon" sizes="180x180" href="icons/apple-touch-icon.png" />` and `<meta name="apple-mobile-web-app-title" content="GatePass" />`.
- Include `<script src="@Assets["js/gp-install.js"]"></script>`.

---

### 2. Cross-Platform Install Detector & Service Worker Update Flow
#### [NEW] `Documenta.Web/wwwroot/js/gp-install.js`
- Captures `beforeinstallprompt` (Android/Desktop Chrome/Edge) and exposes `window.documentaInstall`:
  - `getState()` → `{ isStandalone, isIos, isAndroid, isEmbeddedWebView, canPromptNative, hasUpdate }`
  - `promptInstall()` → triggers native A2HS prompt and records outcome
  - `copyCurrentUrl()` → copies current URL for WhatsApp WebView escape
  - `dismiss(days)` → persists dismissal in `localStorage` (`documenta-install-dismissed-until`)
- Listens for `appinstalled` and Service Worker `controllerchange` / `updatefound` events.

#### [MODIFY] `Documenta.Web/wwwroot/service-worker.js`
- Precache `/icons/icon-192.png`, `/icons/icon-512.png`, `/icons/apple-touch-icon.png`, `/js/gp-install.js`, and `/host/reviews`.
- Support explicit `SKIP_WAITING` message from the UI when a new version is ready (instead of silently swapping mid-session).

---

### 3. Role-Aware Install Banner & Post-Install Warm-Up UI
#### [NEW] `Documenta.Web/Components/Shared/PwaInstallPrompt.razor` + `.razor.cs`
- Mounted in `MainLayout.razor` (and conditionally on `/invite/{token}`):
  - **Already Installed (`isStandalone == true`):** Hidden (except showing an optional **"New version available — Reload"** chip when SW updates, and an **Offline Ready** badge on `/gate/scan`).
  - **Android / Desktop (`canPromptNative == true`):** Compact bottom/top banner with role-specific copy (`nav.gateScan` vs `nav.wallet` vs `nav.reviews`) and **"Install"** button.
  - **iOS Safari (`isIos && !isStandalone`):** Guided 2-step visual modal/drawer (*1. Tap Share `⎙` → 2. Tap "Add to Home Screen"*).
  - **WhatsApp / Embedded WebView (`isEmbeddedWebView`):** Shows **"Open in Chrome / Safari to install"** + **"Copy Link"** button.
- **Post-Install Warm-Up on `GateScan.razor`:** When `isStandalone` is detected on `/gate/scan`, automatically trigger `WarmOfflineCacheAsync()` (fetching JWKS + revocations) if not yet cached.

#### [MODIFY] `Documenta.Web/Localization/locales/{en,es,pt-BR}.json`
- Add all `pwaInstall.*` keys (banner titles per role, iOS steps, WebView escape copy, update prompt) with 100% `es` / `pt-BR` parity and zero hardcoded Razor literals.

---

### 4. Kiosk Mode ("Garita-in-a-Box") & Documentation
#### [MODIFY] `Documenta.Web/Components/Pages/GateScan.razor(.cs)`
- Support `?kiosk=1` query parameter (hides non-gate sidebar links on standalone tablets and keeps screen awake via `navigator.wakeLock?.request('screen')` when supported).
- Ensure operator sign-out clears auth cookies/JWT without clearing `gp-indexeddb` offline JWKS/revocations.

#### [NEW] `docs/guides/mobile-install-guide.md`
- Field-ready 1-page SOP with QR/link instructions for:
  1. Gate Guards (Android/iOS)
  2. Contractors coming from WhatsApp
  3. Host Reviewers
  4. Shared "Garita-in-a-Box" Tablets

---

## Verification Plan

### Automated Tests
1. **Localization & Code Health Gate:**
   ```bash
   python3 scripts/i18n-check.py
   ```
2. **bUnit Component Tests (`Documenta.Tests/PwaInstallPromptTests.cs`):**
   - Verify `PwaInstallPrompt` hides when `isStandalone == true`.
   - Verify Android native prompt button invokes `promptInstall()`, iOS Safari renders the 2-step Share guide, and WhatsApp WebView renders the "Copy Link / Open in Browser" guidance.
3. **Full 4-Stage Pre-Merge CI Gate:**
   ```bash
   ./scripts/ci-local.sh --quiet --report-github
   ```

### Manual Verification
- Open `http://localhost:8080/gate/scan` in Chrome DevTools Mobile Emulation (Android + iOS user agents) and verify:
  - `manifest.webmanifest` passes Chrome DevTools **Application → Manifest** installability checks with zero warnings.
  - `service-worker.js` caches all icons, JS, and offline routes.
