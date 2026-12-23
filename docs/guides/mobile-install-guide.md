# Documenta GatePass — Mobile PWA Install Guide (Field SOP)

Documenta GatePass is an installable, zero-app-store **Progressive Web App (PWA)** with full offline ES256 QR verification and IndexedDB sync (`ADR-0012`).

---

## 1. Gate Controller (*Portería / Garita*)
1. Open `https://<your-host>/gate/scan` in **Chrome (Android)** or **Safari (iOS)**.
2. Tap **Install App** (Android) or **Add to Home Screen** (iOS Safari Share menu → *Add to Home Screen*).
3. Launch **GatePass** from the home screen (or long-press the icon and choose the **Scanner** shortcut).
4. Tap **Refresh Offline Cache** once while online to cache the tenant's ES256 `JWKS` and revocations for offline gate scanning.

## 2. Contractor Admin & Solo Worker (*Mi Credencial* via WhatsApp)
1. If you opened your `/invite/{token}` or `/contractor/wallet` link inside **WhatsApp's in-app browser**, tap **Copy Link** on the banner and open it in **Chrome** or **Safari**.
2. Complete onboarding / view your QR badge, then tap **Save Credential Wallet** → **Install App** (or **Add to Home Screen** on iOS).
3. Your ES256 QR badge and `/contractor/wallet` shell remain accessible even with zero cellular signal at the plant gate.

## 3. Host Admin & Compliance Reviewer (*Aprobación en Terreno*)
1. Open `https://<your-host>/host/reviews` on mobile and install via the top banner.
2. Use the **Reviews** app shortcut to approve 72-hour Emergency Waivers and inspect Live On-Site Muster counts in the field.

## 4. Shared Gate Tablet (*"Garita-in-a-Box"* Kiosk)
1. Open `https://<your-host>/gate/scan?kiosk=1` in Chrome on a rugged Android tablet and select **Install App** (standalone mode).
2. Keep the tablet on a charging dock; GateScan automatically keeps the screen awake (`WakeLock` API) while scanning.
3. At shift handoff, tap **Sign Out** — authentication cookies are cleared **without** wiping the tenant's offline `JWKS` / revocation cache in IndexedDB.
