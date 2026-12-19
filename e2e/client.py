"""Shared HTTP client, multipart uploader, JWT/HMAC helpers, and phase context for DocumentaWeb E2E tests."""
from __future__ import annotations

import hashlib
import hmac
import json
import mimetypes
import urllib.error
import urllib.parse
import urllib.request
import uuid
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any


@dataclass
class HttpResult:
    status: int
    headers: dict[str, str]
    body_bytes: bytes

    @property
    def text(self) -> str:
        return self.body_bytes.decode("utf-8", errors="replace")

    def json(self) -> Any:
        return json.loads(self.text) if self.body_bytes else None


class NoRedirectHandler(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


class E2EClient:
    def __init__(self, base_url: str, timeout: int = 25):
        self.base_url = base_url.rstrip("/")
        self.timeout = timeout
        self._no_redirect_opener = urllib.request.build_opener(NoRedirectHandler())

    def request(
        self,
        method: str,
        path: str,
        body: Any = None,
        token: str | None = None,
        headers: dict[str, str] | None = None,
        allow_redirects: bool = True,
        expected_status: int | tuple[int, ...] | None = None,
    ) -> HttpResult:
        url = path if path.startswith(("http://", "https://")) else f"{self.base_url}{path}"
        hdrs = {"Accept": "application/json"}
        if headers:
            hdrs.update(headers)
        if token:
            hdrs["Authorization"] = f"Bearer {token}"

        data: bytes | None = None
        if isinstance(body, (bytes, bytearray)):
            data = bytes(body)
        elif body is not None:
            data = json.dumps(body).encode("utf-8")
            hdrs.setdefault("Content-Type", "application/json")

        req = urllib.request.Request(url, data=data, headers=hdrs, method=method)
        opener = urllib.request.urlopen if allow_redirects else self._no_redirect_opener.open
        try:
            with opener(req, timeout=self.timeout) as resp:
                res = HttpResult(resp.status, dict(resp.headers.items()), resp.read())
        except urllib.error.HTTPError as err:
            res = HttpResult(err.code, dict(err.headers.items()), err.read())

        if expected_status is not None:
            allowed = (expected_status,) if isinstance(expected_status, int) else expected_status
            if res.status not in allowed:
                raise AssertionError(
                    f"{method} {path} returned HTTP {res.status} (expected {allowed}): {res.text[:500]}"
                )
        return res

    def json(
        self,
        method: str,
        path: str,
        body: Any = None,
        token: str | None = None,
        headers: dict[str, str] | None = None,
        expected_status: int | tuple[int, ...] = (200, 201),
    ) -> Any:
        return self.request(method, path, body=body, token=token, headers=headers, expected_status=expected_status).json()

    def login(self, username: str, password: str = "documenta") -> dict:
        return self.json("POST", "/api/v1/auth/token", {"username": username, "password": password}, expected_status=200)

    def upload_evidence(self, tenant_id: str, file_name: str, content_type: str, content_bytes: bytes, token: str) -> dict:
        boundary = f"----DocE2E{uuid.uuid4().hex}"
        ctype = content_type or mimetypes.guess_type(file_name)[0] or "application/octet-stream"
        payload = (
            f"--{boundary}\r\n"
            f'Content-Disposition: form-data; name="file"; filename="{file_name}"\r\n'
            f"Content-Type: {ctype}\r\n\r\n"
        ).encode("utf-8") + content_bytes + f"\r\n--{boundary}--\r\n".encode("utf-8")
        return self.request(
            "POST",
            f"/api/v1/tenants/{tenant_id}/evidence",
            body=payload,
            token=token,
            headers={"Content-Type": f"multipart/form-data; boundary={boundary}"},
            expected_status=(200, 201),
        ).json()


def hmac_sha256_hex(secret: str, body: bytes) -> str:
    return hmac.new(secret.encode("utf-8"), body, hashlib.sha256).hexdigest()


@dataclass
class E2EContext:
    client: E2EClient
    mock_ai_url: str
    ai_mode: str  # mock | ollama | live
    ai_endpoint_internal: str
    ai_provider: str
    ai_model: str
    ai_api_key: str
    fixtures_dir: Path
    compose_project: str
    whatsapp_secret: str = "e2e-whatsapp-hmac-secret-2026"
    whatsapp_verify_token: str = "e2e-whatsapp-verify-token"
    tenant_id: str = "acme-plant"
    metrics: dict[str, Any] = field(default_factory=dict)
    tokens: dict[str, str] = field(default_factory=dict)

    def token_for(self, username: str, password: str = "documenta") -> str:
        key = f"{username}:{password}"
        if key not in self.tokens:
            self.tokens[key] = self.client.login(username, password)["accessToken"]
        return self.tokens[key]
