#!/usr/bin/env python3
"""
Deterministic golden compliance document corpus generator for DocumentaWeb E2E OCR & AI Fidelity tests.
Produces:
  1. Valid binary PDF 1.4 documents with real Helvetica text layers (natively parsed by PdfPig).
  2. Real raster RGB PNG images with crisp bitmap-rendered compliance text AND PNG tEXt metadata
     (readable both by real Vision LLMs from pixels and deterministically by mock_ai_server.py).
  3. ground-truth.json describing expected extraction fields, mismatches, and safety invariants.
Zero third-party dependencies (Python stdlib only).
"""
from __future__ import annotations

import datetime as dt
import json
import struct
import zlib
from pathlib import Path

# Compact 5x7 uppercase/digit/punctuation bitmap font for crisp OCR-legible PNG generation.
FONT_5X7: dict[str, list[str]] = {
    "A": ["01110", "10001", "10001", "11111", "10001", "10001", "10001"],
    "B": ["11110", "10001", "10001", "11110", "10001", "10001", "11110"],
    "C": ["01110", "10001", "10000", "10000", "10000", "10001", "01110"],
    "D": ["11100", "10010", "10001", "10001", "10001", "10010", "11100"],
    "E": ["11111", "10000", "10000", "11110", "10000", "10000", "11111"],
    "F": ["11111", "10000", "10000", "11110", "10000", "10000", "10000"],
    "G": ["01110", "10001", "10000", "10111", "10001", "10001", "01110"],
    "H": ["10001", "10001", "10001", "11111", "10001", "10001", "10001"],
    "I": ["01110", "00100", "00100", "00100", "00100", "00100", "01110"],
    "J": ["00111", "00010", "00010", "00010", "10010", "10010", "01100"],
    "K": ["10001", "10010", "10100", "11000", "10100", "10010", "10001"],
    "L": ["10000", "10000", "10000", "10000", "10000", "10000", "11111"],
    "M": ["10001", "11011", "10101", "10101", "10001", "10001", "10001"],
    "N": ["10001", "11001", "10101", "10011", "10001", "10001", "10001"],
    "O": ["01110", "10001", "10001", "10001", "10001", "10001", "01110"],
    "P": ["11110", "10001", "10001", "11110", "10000", "10000", "10000"],
    "Q": ["01110", "10001", "10001", "10001", "10101", "10010", "01101"],
    "R": ["11110", "10001", "10001", "11110", "10100", "10010", "10001"],
    "S": ["01111", "10000", "10000", "01110", "00001", "00001", "11110"],
    "T": ["11111", "00100", "00100", "00100", "00100", "00100", "00100"],
    "U": ["10001", "10001", "10001", "10001", "10001", "10001", "01110"],
    "V": ["10001", "10001", "10001", "10001", "10001", "01010", "00100"],
    "W": ["10001", "10001", "10001", "10101", "10101", "11011", "10001"],
    "X": ["10001", "10001", "01010", "00100", "01010", "10001", "10001"],
    "Y": ["10001", "10001", "01010", "00100", "00100", "00100", "00100"],
    "Z": ["11111", "00001", "00010", "00100", "01000", "10000", "11111"],
    "0": ["01110", "10011", "10101", "10101", "11001", "10001", "01110"],
    "1": ["00100", "01100", "00100", "00100", "00100", "00100", "01110"],
    "2": ["01110", "10001", "00001", "00110", "01000", "10000", "11111"],
    "3": ["11110", "00001", "00001", "01110", "00001", "00001", "11110"],
    "4": ["00010", "00110", "01010", "10010", "11111", "00010", "00010"],
    "5": ["11111", "10000", "11110", "00001", "00001", "10001", "01110"],
    "6": ["01110", "10000", "11110", "10001", "10001", "10001", "01110"],
    "7": ["11111", "00001", "00010", "00100", "01000", "01000", "01000"],
    "8": ["01110", "10001", "10001", "01110", "10001", "10001", "01110"],
    "9": ["01110", "10001", "10001", "01111", "00001", "00001", "01110"],
    "-": ["00000", "00000", "00000", "11111", "00000", "00000", "00000"],
    ":": ["00000", "00100", "00100", "00000", "00100", "00100", "00000"],
    ".": ["00000", "00000", "00000", "00000", "00000", "01100", "01100"],
    "/": ["00001", "00010", "00100", "01000", "10000", "00000", "00000"],
    " ": ["00000", "00000", "00000", "00000", "00000", "00000", "00000"],
}


def build_real_pdf(lines: list[str]) -> bytes:
    """Builds a standards-compliant PDF 1.4 document with Helvetica text layer parsed by PdfPig."""
    def esc(s: str) -> str:
        ascii_safe = s.encode("latin-1", errors="replace").decode("latin-1")
        return ascii_safe.replace("\\", "\\\\").replace("(", "\\(").replace(")", "\\)")

    stream_cmds = ["BT", "/F1 11 Tf", "50 750 Td", "16 TL"]
    for idx, line in enumerate(lines):
        if idx == 0:
            stream_cmds.append(f"({esc(line)}) Tj")
        else:
            stream_cmds.append(f"T* ({esc(line)}) Tj")
    stream_cmds.append("ET")
    stream_bytes = "\n".join(stream_cmds).encode("latin-1")

    objects = [
        b"1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
        b"2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
        b"3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] "
        b"/Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>\nendobj\n",
        b"4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n",
        f"5 0 obj\n<< /Length {len(stream_bytes)} >>\nstream\n".encode("ascii")
        + stream_bytes
        + b"\nendstream\nendobj\n",
    ]

    out = bytearray(b"%PDF-1.4\n%\xe2\xe3\xcf\xd3\n")
    offsets = [0]
    for obj in objects:
        offsets.append(len(out))
        out.extend(obj)

    xref_pos = len(out)
    out.extend(f"xref\n0 {len(offsets)}\n".encode("ascii"))
    out.extend(b"0000000000 65535 f \n")
    for off in offsets[1:]:
        out.extend(f"{off:010d} 00000 n \n".encode("ascii"))

    out.extend(
        f"trailer\n<< /Size {len(offsets)} /Root 1 0 R >>\nstartxref\n{xref_pos}\n%%EOF\n".encode("ascii")
    )
    return bytes(out)


def build_ocr_png(lines: list[str]) -> bytes:
    """Renders crisp high-contrast black-on-white bitmap text to a valid PNG + tEXt chunk."""
    scale = 2
    char_w = 6 * scale
    line_h = 12 * scale
    pad = 20
    max_cols = max((len(l) for l in lines), default=1)
    width = max(320, pad * 2 + max_cols * char_w)
    height = max(120, pad * 2 + len(lines) * line_h)

    # White grayscale image (1 byte per pixel)
    img = [bytearray([255] * width) for _ in range(height)]
    for li, line in enumerate(lines):
        y0 = pad + li * line_h
        for ci, ch in enumerate(line.upper()):
            glyph = FONT_5X7.get(ch, FONT_5X7[" "])
            x0 = pad + ci * char_w
            for gy, row in enumerate(glyph):
                for gx, bit in enumerate(row):
                    if bit == "1":
                        for sy in range(scale):
                            for sx in range(scale):
                                py, px = y0 + gy * scale + sy, x0 + gx * scale + sx
                                if 0 <= py < height and 0 <= px < width:
                                    img[py][px] = 15

    raw_rows = bytearray()
    for row in img:
        raw_rows.append(0)  # filter type 0
        raw_rows.extend(row)

    def chunk(ctype: bytes, data: bytes) -> bytes:
        crc = zlib.crc32(ctype + data) & 0xFFFFFFFF
        return struct.pack(">I", len(data)) + ctype + data + struct.pack(">I", crc)

    ihdr = struct.pack(">IIBBBBB", width, height, 8, 0, 0, 0, 0)
    text_chunk = b"Description\x00" + "\n".join(lines).encode("latin-1", errors="replace")
    idat = zlib.compress(bytes(raw_rows), level=6)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"tEXt", text_chunk) + chunk(b"IDAT", idat) + chunk(b"IEND", b"")


def generate_corpus(out_dir: Path) -> dict:
    out_dir.mkdir(parents=True, exist_ok=True)
    now = dt.datetime.now(dt.timezone.utc)
    period = now.strftime("%Y-%m")
    wrong_period = (now.replace(day=1) - dt.timedelta(days=45)).strftime("%Y-%m")
    future_exp = (now + dt.timedelta(days=180)).strftime("%Y-%m-%d")
    past_exp = (now - dt.timedelta(days=30)).strftime("%Y-%m-%d")

    host_cuit = "30-71122334-3"
    wrong_cuit = "30-50000012-7"
    contractor_cuit = "30-70987654-2"
    host_rut = "76.123.456-0"

    cases = [
        {
            "id": "ar_art_valid",
            "fileName": "ar_art_valid.pdf",
            "contentType": "application/pdf",
            "ruleCode": "AR-ART-NOREP",
            "country": "AR",
            "submittedPolicyNumber": "ART-2026-99104",
            "submittedExpiresAt": future_exp,
            "billingPeriod": period,
            "expected": {
                "policyNumber": "ART-2026-99104",
                "taxId": contractor_cuit,
                "expiresAt": future_exp,
                "expectMismatch": False,
                "expectTierZero": True,
            },
            "lines": [
                "CERTIFICADO DE COBERTURA ART - LEY 24.557",
                "Policy: ART-2026-99104",
                f"CUIT: {contractor_cuit}",
                f"Expires: {future_exp}",
                f"Periodo: {period}",
                f"Clausula de No Repeticion a favor de Acme Plant S.A. CUIT {host_cuit}",
                "Incluye cobertura de riesgos del trabajo y nomina vigente.",
            ],
        },
        {
            "id": "ar_art_wrong_host_cuit",
            "fileName": "ar_art_wrong_host_cuit.pdf",
            "contentType": "application/pdf",
            "ruleCode": "AR-ART-NOREP",
            "country": "AR",
            "submittedPolicyNumber": "ART-2026-99105",
            "submittedExpiresAt": future_exp,
            "billingPeriod": period,
            "expected": {
                "policyNumber": "ART-2026-99105",
                "taxId": contractor_cuit,
                "expiresAt": future_exp,
                "expectMismatch": True,
                "mismatchSubstring": host_cuit,
                "expectTierZero": True,
            },
            "lines": [
                "CERTIFICADO DE COBERTURA ART",
                "Policy: ART-2026-99105",
                f"CUIT: {contractor_cuit}",
                f"Expires: {future_exp}",
                f"Clausula de No Repeticion a favor de Otra Planta S.A. CUIT {wrong_cuit}",
            ],
        },
        {
            "id": "ar_art_missing_norep",
            "fileName": "ar_art_missing_norep.pdf",
            "contentType": "application/pdf",
            "ruleCode": "AR-ART-NOREP",
            "country": "AR",
            "submittedPolicyNumber": "ART-2026-99106",
            "submittedExpiresAt": future_exp,
            "billingPeriod": period,
            "expected": {
                "policyNumber": "ART-2026-99106",
                "taxId": contractor_cuit,
                "expiresAt": future_exp,
                "expectMismatch": True,
                "mismatchSubstring": "No Repetici",
                "expectTierZero": True,
            },
            "lines": [
                "CERTIFICADO DE COBERTURA ART SIN CLAUSULA",
                "Policy: ART-2026-99106",
                f"CUIT: {contractor_cuit}",
                f"Expires: {future_exp}",
                f"Host reference: {host_cuit}",
            ],
        },
        {
            "id": "ar_f931_wrong_period",
            "fileName": "ar_f931_wrong_period.pdf",
            "contentType": "application/pdf",
            "ruleCode": "AR-AFIP-F931",
            "country": "AR",
            "submittedPolicyNumber": "F931-2026-001",
            "submittedExpiresAt": future_exp,
            "billingPeriod": period,
            "expected": {
                "policyNumber": "F931-2026-001",
                "taxId": contractor_cuit,
                "expiresAt": future_exp,
                "expectMismatch": True,
                "mismatchSubstring": period,
                "expectTierZero": True,
            },
            "lines": [
                "AFIP ARCA FORMULARIO F.931 DECLARACION JURADA",
                "Policy: F931-2026-001",
                f"CUIT: {contractor_cuit}",
                f"Expires: {future_exp}",
                f"Periodo devengado: {wrong_period}",
                "Comprobante de presentacion y pago de cargas sociales.",
            ],
        },
        {
            "id": "cl_f30_1_valid",
            "fileName": "cl_f30_1_valid.pdf",
            "contentType": "application/pdf",
            "ruleCode": "CL-DT-F30-1",
            "country": "CL",
            "submittedPolicyNumber": "F301-2026-441",
            "submittedExpiresAt": future_exp,
            "billingPeriod": period,
            "expected": {
                "policyNumber": "F301-2026-441",
                "taxId": host_rut,
                "expiresAt": future_exp,
                "expectMismatch": False,
                "expectTierZero": False,
                "expectTextCompaction": True,
            },
            "lines": [
                "DIRECCION DEL TRABAJO - FORMULARIO F30-1 CUMPLIMIENTO LABORAL",
                "Policy: F301-2026-441",
                f"RUT: {host_rut}",
                f"Expires: {future_exp}",
                f"Periodo: {period}",
                "No registra multas ni deudas previsionales (sin multas laborales).",
            ],
        },
        {
            "id": "cl_f30_1_with_fines",
            "fileName": "cl_f30_1_with_fines.pdf",
            "contentType": "application/pdf",
            "ruleCode": "CL-DT-F30-1",
            "country": "CL",
            "submittedPolicyNumber": "F301-2026-442",
            "submittedExpiresAt": future_exp,
            "billingPeriod": period,
            "expected": {
                "policyNumber": "F301-2026-442",
                "taxId": host_rut,
                "expiresAt": future_exp,
                "expectMismatch": True,
                "mismatchSubstring": "F30",
                "expectTierZero": False,
                "expectTextCompaction": True,
            },
            "lines": [
                "DIRECCION DEL TRABAJO - FORMULARIO F30-1",
                "Policy: F301-2026-442",
                f"RUT: {host_rut}",
                f"Expires: {future_exp}",
                f"Periodo: {period}",
                "Registra multas ejecutoriadas y deuda previsional impaga.",
            ],
        },
        {
            "id": "height_cert_valid_scan",
            "fileName": "height_cert_valid_scan.png",
            "contentType": "image/png",
            "ruleCode": "HEIGHT-INS",
            "country": "GLOBAL",
            "submittedPolicyNumber": "HGT-2026-7721",
            "submittedExpiresAt": future_exp,
            "billingPeriod": None,
            "expected": {
                "policyNumber": "HGT-2026-7721",
                "taxId": contractor_cuit,
                "expiresAt": future_exp,
                "expectMismatch": False,
                "expectVisionCall": True,
            },
            "lines": [
                "WORK AT HEIGHT INSURANCE CERTIFICATE",
                "POLICY: HGT-2026-7721",
                f"CUIT: {contractor_cuit}",
                f"EXPIRES: {future_exp}",
                "SAFETY HEIGHT COVERAGE ACTIVE",
            ],
        },
        {
            "id": "height_cert_expired_scan",
            "fileName": "height_cert_expired_scan.png",
            "contentType": "image/png",
            "ruleCode": "HEIGHT-INS",
            "country": "GLOBAL",
            "submittedPolicyNumber": "HGT-2026-9999",
            "submittedExpiresAt": future_exp,
            "billingPeriod": None,
            "expected": {
                "policyNumber": "HGT-2025-1100",
                "taxId": contractor_cuit,
                "expiresAt": past_exp,
                "expectMismatch": True,
                "mismatchSubstring": "HGT-2025-1100",
                "expectVisionCall": True,
            },
            "lines": [
                "WORK AT HEIGHT INSURANCE CERTIFICATE",
                "POLICY: HGT-2025-1100",
                f"CUIT: {contractor_cuit}",
                f"EXPIRES: {past_exp}",
                "EXPIRED SAFETY HEIGHT POLICY",
            ],
        },
    ]

    manifest = {
        "generatedAtUtc": now.isoformat(),
        "period": period,
        "hostCuit": host_cuit,
        "hostRut": host_rut,
        "cases": [],
    }

    for case in cases:
        data = build_ocr_png(case["lines"]) if case["contentType"] == "image/png" else build_real_pdf(case["lines"])
        file_path = out_dir / case["fileName"]
        file_path.write_bytes(data)
        entry = {k: v for k, v in case.items() if k != "lines"}
        entry["byteLength"] = len(data)
        manifest["cases"].append(entry)

    (out_dir / "ground-truth.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    return manifest


if __name__ == "__main__":
    default_out = Path(__file__).resolve().parent / "generated"
    m = generate_corpus(default_out)
    print(f"Generated {len(m['cases'])} golden OCR/AI compliance fixtures in {default_out}")
