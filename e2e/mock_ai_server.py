#!/usr/bin/env python3
"""
Deterministic OpenAI + Ollama compatible Vision/LLM sidecar for DocumentaWeb E2E tests.
- Accepts POST /api/chat (Ollama) and POST /v1/chat/completions (OpenAI-Compatible)
- Inspects real base64-encoded PNG tEXt metadata or compacted PDF text sent over HTTP
- Records every call for contract assertions (GET /_e2e/requests, POST /_e2e/reset)
- Zero external pip dependencies (Python 3.12 stdlib only)
"""
from __future__ import annotations

import argparse
import base64
import json
import re
import struct
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from threading import Lock

LOCK = Lock()
REQUEST_LOG: list[dict] = []


def extract_png_text_chunks(raw: bytes) -> str:
    """Reads PNG tEXt chunks (Latin-1 key\\x00value) from a real PNG payload."""
    if not raw.startswith(b"\x89PNG\r\n\x1a\n"):
        return ""
    pos = 8
    chunks: list[str] = []
    while pos + 8 <= len(raw):
        length, ctype = struct.unpack(">I4s", raw[pos : pos + 8])
        data = raw[pos + 8 : pos + 8 + length]
        pos += 12 + length
        if ctype == b"tEXt" and b"\x00" in data:
            _, val = data.split(b"\x00", 1)
            chunks.append(val.decode("latin-1", errors="replace"))
        elif ctype == b"IEND":
            break
    return "\n".join(chunks)


def parse_document_fields(text: str) -> dict:
    pol = re.search(r"(?:Policy|P[oó]liza|Certificado)\s*[:#]?\s*([A-Z0-9][A-Z0-9\-/]{3,24})", text, re.IGNORECASE)
    tax = re.search(
        r"(?:CUIT|CUIL|RUT|Tax\s*ID)\s*[:#]?\s*([0-9]{2}-[0-9]{8}-[0-9]|[0-9]{1,2}\.[0-9]{3}\.[0-9]{3}-[0-9Kk]|[A-Z0-9\-]{6,18})",
        text,
        re.IGNORECASE,
    )
    exp = re.search(
        r"(?:Expires|Valid\s*Until|Vencimiento|Vigencia)\s*[:#]?\s*(\d{4}-\d{2}-\d{2})",
        text,
        re.IGNORECASE,
    )
    keywords: list[str] = []
    for kw in [
        "height", "insurance", "art", "no repeticion", "no repetición",
        "f.931", "f30-1", "sin multas", "certificate", "safety",
    ]:
        if kw in text.lower():
            keywords.append(kw)

    found = sum(1 for v in (pol, tax, exp) if v is not None)
    confidence = round(0.55 + 0.14 * found, 2)
    return {
        "policyNumber": pol.group(1).strip() if pol else None,
        "taxId": tax.group(1).strip() if tax else None,
        "expiresAtUtc": exp.group(1).strip() if exp else None,
        "keywords": keywords[:8],
        "confidenceScore": min(0.97, confidence),
        "summary": f"Mock vision/LLM extracted {found}/3 core compliance fields.",
    }


class MockAiHandler(BaseHTTPRequestHandler):
    def log_message(self, format: str, *args) -> None:  # noqa: A002
        return

    def _send_json(self, status: int, body: dict | list) -> None:
        raw = json.dumps(body).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def do_GET(self) -> None:  # noqa: N802
        if self.path == "/health":
            self._send_json(200, {"status": "ok"})
            return
        if self.path == "/_e2e/requests":
            with LOCK:
                self._send_json(200, {"count": len(REQUEST_LOG), "requests": list(REQUEST_LOG)})
            return
        self._send_json(404, {"error": "not-found"})

    def do_POST(self) -> None:  # noqa: N802
        if self.path == "/_e2e/reset":
            with LOCK:
                REQUEST_LOG.clear()
            self._send_json(200, {"reset": True})
            return

        length = int(self.headers.get("Content-Length", "0"))
        body_raw = self.rfile.read(length)
        payload = json.loads(body_raw.decode("utf-8")) if body_raw else {}

        messages = payload.get("messages", [])
        user_msg = next((m for m in reversed(messages) if m.get("role") == "user"), {})
        content = user_msg.get("content", "")

        has_image = False
        extracted_source_text = ""

        # Ollama vision payload: user.images = [base64]
        images = user_msg.get("images") or []
        if images:
            has_image = True
            img_bytes = base64.b64decode(images[0])
            extracted_source_text = extract_png_text_chunks(img_bytes)
        elif isinstance(content, list):
            # OpenAI multimodal content array
            parts: list[str] = []
            for part in content:
                if part.get("type") == "text":
                    parts.append(part.get("text", ""))
                elif part.get("type") == "image_url":
                    has_image = True
                    url = (part.get("image_url") or {}).get("url", "")
                    if "," in url:
                        img_bytes = base64.b64decode(url.split(",", 1)[1])
                        parts.append(extract_png_text_chunks(img_bytes))
            extracted_source_text = "\n".join(parts)
        else:
            extracted_source_text = str(content)

        fields = parse_document_fields(extracted_source_text)
        result_json = json.dumps(fields)

        max_tokens = (
            (payload.get("options") or {}).get("num_predict")
            or payload.get("max_tokens")
            or 0
        )

        with LOCK:
            REQUEST_LOG.append({
                "path": self.path,
                "model": payload.get("model"),
                "hasImage": has_image,
                "maxTokens": max_tokens,
                "userTextChars": len(str(content)),
                "extracted": fields,
            })

        prompt_tokens = max(32, len(extracted_source_text) // 4 + (90 if has_image else 20))
        completion_tokens = max(16, len(result_json) // 4)

        if self.path.rstrip("/").endswith("/api/chat"):
            self._send_json(200, {
                "model": payload.get("model", "documenta-ocr"),
                "message": {"role": "assistant", "content": result_json},
                "done": True,
                "prompt_eval_count": prompt_tokens,
                "eval_count": completion_tokens,
            })
            return

        if self.path.rstrip("/").endswith("/chat/completions"):
            self._send_json(200, {
                "id": "chatcmpl-e2e-mock",
                "object": "chat.completion",
                "model": payload.get("model", "gpt-4o-mini"),
                "choices": [{
                    "index": 0,
                    "message": {"role": "assistant", "content": result_json},
                    "finish_reason": "stop",
                }],
                "usage": {
                    "prompt_tokens": prompt_tokens,
                    "completion_tokens": completion_tokens,
                    "total_tokens": prompt_tokens + completion_tokens,
                },
            })
            return

        self._send_json(404, {"error": f"unsupported path {self.path}"})


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--host", default="0.0.0.0")
    parser.add_argument("--port", type=int, default=8090)
    args = parser.parse_args()
    server = ThreadingHTTPServer((args.host, args.port), MockAiHandler)
    server.serve_forever()


if __name__ == "__main__":
    main()
