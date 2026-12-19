#!/usr/bin/env python3
"""
Automated marketing screenshot capture & Google Drive uploader for Documenta GatePass.
- Seeds realistic GatePass + Argentina/Chile Country Pack data against a running stack
- Drives local Chrome via Chrome DevTools Protocol (zero pip/npm dependencies)
- Captures crisp 1920x1080 (and 390x844 mobile) Dark Mode screenshots in the target locale
- Optionally uploads/updates each PNG directly into its mapped Google Drive VID-XX folder via `gdrive`
"""
from __future__ import annotations

import argparse
import base64
import datetime as dt
import hashlib
import json
import os
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import time
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_MANIFEST = ROOT / "docs" / "marketing" / "screenshot-manifest.json"
DEFAULT_OUT = ROOT / "docs" / "marketing" / "captures"


# ---------------------------------------------------------------------------
# Minimal stdlib RFC 6455 WebSocket client for local Chrome DevTools Protocol
# ---------------------------------------------------------------------------
class CdpClient:
    def __init__(self, ws_url: str):
        parsed = urllib.parse.urlparse(ws_url)
        host = parsed.hostname or "127.0.0.1"
        port = parsed.port or 80
        path = parsed.path + (f"?{parsed.query}" if parsed.query else "")
        self._sock = socket.create_connection((host, port), timeout=30)
        key = base64.b64encode(os.urandom(16)).decode("ascii")
        req = (
            f"GET {path} HTTP/1.1\r\n"
            f"Host: {host}:{port}\r\n"
            "Upgrade: websocket\r\n"
            "Connection: Upgrade\r\n"
            f"Sec-WebSocket-Key: {key}\r\n"
            "Sec-WebSocket-Version: 13\r\n\r\n"
        )
        self._sock.sendall(req.encode("ascii"))
        buf = b""
        while b"\r\n\r\n" not in buf:
            buf += self._sock.recv(4096)
        if b"101 " not in buf.split(b"\r\n", 1)[0]:
            raise RuntimeError(f"CDP WebSocket handshake failed: {buf[:200]!r}")
        self._id = 0

    def _recv_exact(self, n: int) -> bytes:
        out = bytearray()
        while len(out) < n:
            chunk = self._sock.recv(n - len(out))
            if not chunk:
                raise ConnectionError("CDP socket closed")
            out.extend(chunk)
        return bytes(out)

    def _send_frame(self, text: str) -> None:
        payload = text.encode("utf-8")
        mask = os.urandom(4)
        header = bytearray([0x81])
        ln = len(payload)
        if ln < 126:
            header.append(0x80 | ln)
        elif ln < 65536:
            header.append(0x80 | 126)
            header.extend(struct.pack("!H", ln))
        else:
            header.append(0x80 | 127)
            header.extend(struct.pack("!Q", ln))
        header.extend(mask)
        masked = bytes(b ^ mask[i % 4] for i, b in enumerate(payload))
        self._sock.sendall(bytes(header) + masked)

    def _recv_frame(self) -> str:
        while True:
            b1, b2 = self._recv_exact(2)
            opcode = b1 & 0x0F
            ln = b2 & 0x7F
            if ln == 126:
                ln = struct.unpack("!H", self._recv_exact(2))[0]
            elif ln == 127:
                ln = struct.unpack("!Q", self._recv_exact(8))[0]
            data = self._recv_exact(ln)
            if opcode == 0x8:
                raise ConnectionError("CDP closed")
            if opcode == 0x9:  # ping -> pong
                self._sock.sendall(bytes([0x8A, 0x80]) + os.urandom(4))
                continue
            if opcode in (0x1, 0x0):
                return data.decode("utf-8")

    def call(self, method: str, params: dict | None = None) -> dict:
        self._id += 1
        cid = self._id
        self._send_frame(json.dumps({"id": cid, "method": method, "params": params or {}}))
        while True:
            msg = json.loads(self._recv_frame())
            if msg.get("id") == cid:
                if "error" in msg:
                    raise RuntimeError(f"CDP {method} failed: {msg['error']}")
                return msg.get("result", {})

    def close(self) -> None:
        try:
            self._sock.close()
        except Exception:
            pass


def find_chrome() -> str:
    candidates = [
        os.environ.get("CHROME_BIN", ""),
        "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
        "/Applications/Chromium.app/Contents/MacOS/Chromium",
        "/Applications/Brave Browser.app/Contents/MacOS/Brave Browser",
        shutil.which("google-chrome") or "",
        shutil.which("chromium") or "",
        shutil.which("chromium-browser") or "",
    ]
    for c in candidates:
        if c and Path(c).exists():
            return c
    raise RuntimeError("No Chrome/Chromium binary found. Set CHROME_BIN or install Google Chrome.")


def api_json(base_url: str, method: str, path: str, body: dict | None = None, token: str | None = None) -> dict | list | None:
    data = None if body is None else json.dumps(body).encode("utf-8")
    headers = {"Accept": "application/json"}
    if data is not None:
        headers["Content-Type"] = "application/json"
    if token:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(f"{base_url.rstrip('/')}{path}", data=data, headers=headers, method=method)
    with urllib.request.urlopen(req, timeout=20) as resp:
        raw = resp.read().decode("utf-8")
        return json.loads(raw) if raw else None


def seed_rich_demo_data(base_url: str) -> None:
    """Seeds realistic LATAM packs, contractors, workers, equipment, credentials & gate scans."""
    admin_tok = api_json(base_url, "POST", "/api/v1/auth/token", {"username": "admin", "password": "documenta"})["accessToken"]
    bob_tok = api_json(base_url, "POST", "/api/v1/auth/token", {"username": "bob", "password": "documenta"})["accessToken"]
    gate_tok = api_json(base_url, "POST", "/api/v1/auth/token", {"username": "gate1", "password": "documenta"})["accessToken"]

    tenant = "acme-plant"
    now = dt.datetime.now(dt.timezone.utc)
    api_json(base_url, "POST", f"/api/v1/tenants/{tenant}/country-packs/AR/provision", {}, admin_tok)
    api_json(base_url, "POST", f"/api/v1/tenants/{tenant}/country-packs/CL/provision", {}, admin_tok)

    orgs = [
        ("patagonia-industrial", "Patagonia Servicios Industriales S.R.L.", "30-70987654-2"),
        ("andes-mineria", "Andes Minería & Izaje SpA", "76.123.456-0"),
    ]
    for org_id, name, tax_id in orgs:
        try:
            api_json(
                base_url,
                "POST",
                f"/api/v1/tenants/{tenant}/contractors",
                {
                    "contractorOrgId": org_id,
                    "name": name,
                    "taxId": tax_id,
                    "isIndependent": False,
                    "allowedSiteIds": ["plant-north"],
                    "contractStartUtc": (now - dt.timedelta(days=20)).isoformat(),
                    "contractEndUtc": (now + dt.timedelta(days=320)).isoformat(),
                },
                admin_tok,
            )
        except Exception:
            pass

    worker = api_json(
        base_url,
        "POST",
        f"/api/v1/tenants/{tenant}/workers",
        {
            "contractorOrgId": "patagonia-industrial",
            "fullName": "Carlos Méndez",
            "documentNumber": "DNI-34812904",
            "assignedProfileCodes": [],
            "photoStorageKey": None,
        },
        admin_tok,
    )
    equip = api_json(
        base_url,
        "POST",
        f"/api/v1/tenants/{tenant}/equipment",
        {
            "contractorOrgId": "patagonia-industrial",
            "assetCategory": "AutomatedLadder",
            "serialNumber": "LAD-409",
            "label": "Plataforma Tijera #LAD-409",
            "assignedProfileCodes": [],
        },
        admin_tok,
    )
    qr = api_json(base_url, "GET", f"/api/v1/tenants/{tenant}/workers/{worker['id']}/qr", token=admin_tok)
    api_json(
        base_url,
        "POST",
        f"/api/v1/tenants/{tenant}/gate/scan",
        {"token": qr["token"], "siteId": "plant-north", "gateId": "gate-1", "direction": 0},
        gate_tok,
    )
    api_json(
        base_url,
        "POST",
        f"/api/v1/tenants/{tenant}/equipment/{equip['id']}/preuse-checks",
        {
            "items": [
                {"code": "HYD-LEAK", "label": "Sin fugas hidráulicas", "passed": True, "isCritical": True, "notes": "OK"},
                {"code": "GUARDRAIL", "label": "Barandas firmes", "passed": True, "isCritical": True, "notes": "OK"},
            ]
        },
        admin_tok,
    )
    # Also ensure bob_tok is warm
    assert bob_tok


def capture_shots(base_url: str, manifest: dict, out_dir: Path, locale: str, theme: str, video_filter: str | None) -> list[tuple[dict, Path]]:
    chrome = find_chrome()
    user_data = tempfile.mkdtemp(prefix="documenta-shots-")
    port = 9222
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        port = s.getsockname()[1]

    proc = subprocess.Popen(
        [
            chrome,
            "--headless=new",
            "--disable-gpu",
            "--no-first-run",
            "--no-default-browser-check",
            "--hide-scrollbars",
            f"--remote-debugging-port={port}",
            f"--user-data-dir={user_data}",
            "about:blank",
        ],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    )

    captured: list[tuple[dict, Path]] = []
    cdp: CdpClient | None = None
    try:
        ws_url = ""
        for _ in range(40):
            try:
                tabs = json.loads(urllib.request.urlopen(f"http://127.0.0.1:{port}/json/list", timeout=2).read().decode("utf-8"))
                page = next((t for t in tabs if t.get("type") == "page" and t.get("webSocketDebuggerUrl")), None)
                if page:
                    ws_url = page["webSocketDebuggerUrl"]
                    break
            except Exception:
                time.sleep(0.25)
        if not ws_url:
            raise RuntimeError("Headless Chrome CDP did not become ready.")

        cdp = CdpClient(ws_url)
        cdp.call("Page.enable")
        cdp.call("Network.enable")

        # 1. Authenticate using the real /login form (preserves ASP.NET Core antiforgery token)
        cdp.call("Page.navigate", {"url": f"{base_url.rstrip('/')}/set-language?lang={urllib.parse.quote(locale)}&returnUrl=/login"})
        time.sleep(1.8)
        cdp.call(
            "Runtime.evaluate",
            {
                "expression": f"""
                (() => {{
                  localStorage.setItem('documenta-theme', {json.dumps(theme)});
                  document.documentElement.setAttribute('data-theme', {json.dumps(theme)});
                  const form = document.querySelector('form[action="/auth/login"]') || document.querySelector('form');
                  if (form) {{
                    const u = form.querySelector('input[name="username"]');
                    const p = form.querySelector('input[name="password"]');
                    if (u) u.value = 'admin';
                    if (p) p.value = 'documenta';
                    form.submit();
                  }}
                }})();
                """
            },
        )
        time.sleep(2.5)

        shots = manifest["shots"]
        if video_filter:
            shots = [s for s in shots if video_filter.upper() in s["videoId"].upper()]

        for shot in shots:
            w, h = int(shot["width"]), int(shot["height"])
            cdp.call(
                "Emulation.setDeviceMetricsOverride",
                {"width": w, "height": h, "deviceScaleFactor": 2 if w < 500 else 1, "mobile": w < 500},
            )
            url = f"{base_url.rstrip('/')}{shot['path']}"
            cdp.call("Page.navigate", {"url": url})
            time.sleep(float(shot.get("waitSeconds", 2.0)))
            # Ensure dark/light theme attribute stays active after navigation
            cdp.call(
                "Runtime.evaluate",
                {"expression": f"document.documentElement.setAttribute('data-theme', {json.dumps(theme)});"},
            )
            time.sleep(0.4)
            shot_res = cdp.call("Page.captureScreenshot", {"format": "png", "fromSurface": True})
            png_bytes = base64.b64decode(shot_res["data"])

            dest = out_dir / shot["videoId"] / shot["fileName"]
            dest.parent.mkdir(parents=True, exist_ok=True)
            dest.write_bytes(png_bytes)
            captured.append((shot, dest))
            print(f"  [SHOT] {shot['videoId']}/{shot['fileName']} ({w}x{h}, {len(png_bytes)//1024} KB)")
    finally:
        if cdp:
            cdp.close()
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except Exception:
            proc.kill()
        shutil.rmtree(user_data, ignore_errors=True)

    return captured


def _run_gdrive_with_retry(cmd: list[str], capture_output: bool = False) -> str:
    delays = (2.0, 4.0, 8.0, 12.0)
    for attempt in range(len(delays) + 1):
        res = subprocess.run(cmd, capture_output=True, text=True)
        if res.returncode == 0:
            return res.stdout if capture_output else ""
        err = (res.stderr or "") + (res.stdout or "")
        if ("RATE_LIMIT_EXCEEDED" in err or "rateLimitExceeded" in err) and attempt < len(delays):
            wait_s = delays[attempt]
            print(f"  [DRIVE RETRY] rate-limited, waiting {wait_s:.0f}s before retry {attempt + 1}/{len(delays)}...")
            time.sleep(wait_s)
            continue
        raise RuntimeError(f"Command {' '.join(cmd)} failed ({res.returncode}): {err.strip()[:400]}")
    return ""


def upload_to_gdrive(captured: list[tuple[dict, Path]], skip_existing: bool = False) -> None:
    """Idempotently uploads or updates each screenshot in its mapped Google Drive VID-XX folder."""
    folder_cache: dict[str, dict[str, str]] = {}
    for shot, file_path in captured:
        fid = shot["driveFolderId"]
        if fid not in folder_cache:
            out = _run_gdrive_with_retry(["gdrive", "readonly", "ls", fid], capture_output=True)
            existing: dict[str, str] = {}
            for line in out.splitlines()[2:]:
                parts = line.split()
                if len(parts) >= 2:
                    existing[parts[1]] = parts[0]
            folder_cache[fid] = existing
            time.sleep(0.5)

        existing_id = folder_cache[fid].get(file_path.name)
        if existing_id:
            if skip_existing:
                print(f"  [DRIVE SKIP] {shot['videoId']}/{file_path.name} (already present: {existing_id})")
                continue
            _run_gdrive_with_retry(["gdrive", "mutate", "update", existing_id, str(file_path)])
            print(f"  [DRIVE UPDATE] {shot['videoId']}/{file_path.name} -> {existing_id}")
        else:
            _run_gdrive_with_retry(["gdrive", "mutate", "upload", str(file_path), "--parent", fid])
            print(f"  [DRIVE UPLOAD] {shot['videoId']}/{file_path.name} -> folder {fid}")
        time.sleep(0.8)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--base-url", default="")
    parser.add_argument("--manifest", default=str(DEFAULT_MANIFEST))
    parser.add_argument("--out-dir", default=str(DEFAULT_OUT))
    parser.add_argument("--locale", default=None)
    parser.add_argument("--theme", default=None)
    parser.add_argument("--video", default=None, help="Optional filter e.g. VID-02")
    parser.add_argument("--skip-seed", action="store_true")
    parser.add_argument("--upload-gdrive", action="store_true")
    parser.add_argument("--upload-only", action="store_true", help="Upload already-captured PNGs from --out-dir without launching Chrome")
    parser.add_argument("--skip-existing", action="store_true", help="Skip files already present in the target Google Drive folder")
    args = parser.parse_args()

    manifest = json.loads(Path(args.manifest).read_text(encoding="utf-8"))
    out_dir = Path(args.out_dir)

    if args.upload_only:
        shots = manifest["shots"]
        if args.video:
            shots = [s for s in shots if args.video.upper() in s["videoId"].upper()]
        captured = [(s, out_dir / s["videoId"] / s["fileName"]) for s in shots if (out_dir / s["videoId"] / s["fileName"]).exists()]
        if not captured:
            print(f"❌ No captured PNGs found in {out_dir}.", file=sys.stderr)
            return 1
        print(f"==> Uploading {len(captured)} captured screenshot(s) to Google Drive")
        upload_to_gdrive(captured, skip_existing=args.skip_existing)
        print("✅ All screenshots synced to Google Drive.")
        return 0

    if not args.base_url:
        print("❌ --base-url is required unless --upload-only is set.", file=sys.stderr)
        return 2

    locale = args.locale or manifest.get("defaultLocale", "es-AR")
    theme = args.theme or manifest.get("defaultTheme", "dark")

    if not args.skip_seed:
        print(f"==> Seeding realistic LATAM GatePass demo data at {args.base_url}")
        seed_rich_demo_data(args.base_url)

    print(f"==> Capturing screenshots (locale={locale}, theme={theme})")
    captured = capture_shots(args.base_url, manifest, out_dir, locale, theme, args.video)
    print(f"✅ Captured {len(captured)} marketing screenshot(s) in {out_dir}")

    if args.upload_gdrive:
        print("==> Uploading screenshots to Google Drive VID-01..VID-08 folders")
        upload_to_gdrive(captured)
        print("✅ All screenshots synced to Google Drive.")

    return 0


if __name__ == "__main__":
    sys.exit(main())
