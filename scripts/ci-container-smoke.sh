#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

QUIET=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    --quiet|-q)
      QUIET=1
      shift
      ;;
    *)
      echo "Usage: ./scripts/ci-container-smoke.sh [--quiet|-q]" >&2
      exit 2
      ;;
  esac
done

PROJECT_NAME="documenta-smoke-$$"
COMPOSE_ARGS=(-p "$PROJECT_NAME" -f compose.yaml -f compose.ci.yaml)
CONNECTED_NETWORK=""
SELF_CONTAINER_ID=""
WORK_DIR="$(mktemp -d)"

cleanup() {
  rm -rf "$WORK_DIR"
  if [[ -n "$CONNECTED_NETWORK" && -n "$SELF_CONTAINER_ID" ]]; then
    docker network disconnect -f "$CONNECTED_NETWORK" "$SELF_CONTAINER_ID" >/dev/null 2>&1 || true
  fi
  docker compose "${COMPOSE_ARGS[@]}" --profile tools down -v --remove-orphans >/dev/null 2>&1 || true
}
trap cleanup EXIT

log() {
  if [[ "$QUIET" -eq 0 ]]; then
    echo "$@"
  fi
}

run_logged() {
  local label="$1"
  shift
  log "==> $label"
  if ! "$@" >"$WORK_DIR/cmd.log" 2>&1; then
    echo "❌ FAILED: $label" >&2
    cat "$WORK_DIR/cmd.log" >&2
    exit 1
  fi
}

run_logged "1/6 Building chiseled .NET 10 container images (web + console)" \
  docker compose "${COMPOSE_ARGS[@]}" --profile tools build

# Verify non-root execution user on built chiseled runtime image
WEB_IMAGE_USER="$(docker image inspect documenta-web:ci-local --format '{{.Config.User}}')"
if [[ -z "$WEB_IMAGE_USER" || "$WEB_IMAGE_USER" == "0" || "$WEB_IMAGE_USER" == "root" ]]; then
  echo "❌ FAILED: documenta-web:ci-local must run as non-root chiseled user (found '${WEB_IMAGE_USER:-root}')." >&2
  exit 1
fi

run_logged "2/6 Booting read-only chiseled stack (mongo:8.0 + minio + web) and waiting for --healthcheck" \
  docker compose "${COMPOSE_ARGS[@]}" up -d --wait

resolve_base_url() {
  if [[ -f /.dockerenv ]]; then
    if [[ -z "$CONNECTED_NETWORK" ]]; then
      SELF_CONTAINER_ID="$(hostname)"
      CONNECTED_NETWORK="${PROJECT_NAME}_documenta-net"
      docker network connect "$CONNECTED_NETWORK" "$SELF_CONTAINER_ID"
    fi
    echo "http://web:8080"
  else
    local addr
    addr="$(docker compose "${COMPOSE_ARGS[@]}" port web 8080 | head -n 1 | tr -d '\r')"
    if [[ -z "$addr" ]]; then
      return 1
    fi
    echo "http://${addr}"
  fi
}

BASE_URL="$(resolve_base_url || true)"
if [[ -z "$BASE_URL" ]]; then
  echo "❌ FAILED: could not resolve endpoint for chiseled web container." >&2
  exit 1
fi

log "==> 3/6 Verifying /health/live, /health/ready (MongoDB + S3), and /_framework/blazor.web.js"
LIVE_JSON="$(curl -fsS "${BASE_URL}/health/live")"
READY_JSON="$(curl -fsS "${BASE_URL}/health/ready")"
BLAZOR_JS_BYTES="$(curl -fsS "${BASE_URL}/_framework/blazor.web.js" | wc -c | tr -d ' ')"

python3 - "$LIVE_JSON" "$READY_JSON" "$BLAZOR_JS_BYTES" <<'PY'
import json
import sys

live = json.loads(sys.argv[1])
ready = json.loads(sys.argv[2])
js_bytes = int(sys.argv[3])

live_status = live.get("status") or live.get("Status")
ready_status = ready.get("status") or ready.get("Status")
storage = ready.get("storage") or ready.get("Storage")
blob = ready.get("blobStorage") or ready.get("BlobStorage")

if live_status != "Healthy":
    raise SystemExit(f"/health/live unexpected payload: {live}")
if ready_status != "Healthy" or storage != "MongoDB" or blob != "S3":
    raise SystemExit(f"/health/ready unexpected payload: {ready}")
if js_bytes < 1000:
    raise SystemExit(f"/_framework/blazor.web.js too small ({js_bytes} bytes) — static web assets broken")
PY

run_logged "4/6 Verifying operational CLI chiseled container (console profile)" \
  docker compose "${COMPOSE_ARGS[@]}" --profile tools run --rm console

log "==> 5/6 Writing CQRS event + ES256 tenant JWKS to MongoDB 8.0 before container restart"
JWKS_BEFORE="$(python3 - "$BASE_URL" <<'PY'
import json
import sys
import urllib.request

base = sys.argv[1]

def call(method, path, body=None, token=None):
    data = None if body is None else json.dumps(body).encode("utf-8")
    headers = {"Accept": "application/json"}
    if data is not None:
        headers["Content-Type"] = "application/json"
    if token:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(f"{base}{path}", data=data, headers=headers, method=method)
    with urllib.request.urlopen(req, timeout=15) as resp:
        raw = resp.read().decode("utf-8")
        return json.loads(raw) if raw else None

tok = call("POST", "/api/v1/auth/token", {"username": "admin", "password": "documenta"})["accessToken"]
call(
    "POST",
    "/api/v1/tenants/acme-plant/contractors",
    {
        "contractorOrgId": "ci-smoke-org",
        "name": "CI Smoke Contractor LLC",
        "taxId": "TAX-CI-001",
        "isIndependent": False,
        "allowedSiteIds": ["plant-north"],
    },
    tok,
)
orgs = call("GET", "/api/v1/tenants/acme-plant/contractors", token=tok)
if not any((o.get("contractorOrgId") or o.get("ContractorOrgId")) == "ci-smoke-org" for o in orgs):
    raise SystemExit("ci-smoke-org not found in projection immediately after write")

jwks = call("GET", "/.well-known/gate-jwks/acme-plant")
kids = [k.get("kid") for k in jwks.get("keys", [])]
if not kids:
    raise SystemExit(f"Empty JWKS keys before restart: {jwks}")
print(json.dumps(kids))
PY
)"

run_logged "6/6 Restarting web container and verifying MongoDB 8.0 persistence rehydration" \
  docker compose "${COMPOSE_ARGS[@]}" restart web

for _ in $(seq 1 30); do
  CANDIDATE_URL="$(resolve_base_url || true)"
  if [[ -n "$CANDIDATE_URL" ]] && curl -fsS "${CANDIDATE_URL}/health/ready" >/dev/null 2>&1; then
    BASE_URL="$CANDIDATE_URL"
    break
  fi
  sleep 1
done

python3 - "$BASE_URL" "$JWKS_BEFORE" <<'PY'
import json
import sys
import urllib.request

base = sys.argv[1]
kids_before = json.loads(sys.argv[2])

def call(method, path, body=None, token=None):
    data = None if body is None else json.dumps(body).encode("utf-8")
    headers = {"Accept": "application/json"}
    if data is not None:
        headers["Content-Type"] = "application/json"
    if token:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(f"{base}{path}", data=data, headers=headers, method=method)
    with urllib.request.urlopen(req, timeout=15) as resp:
        raw = resp.read().decode("utf-8")
        return json.loads(raw) if raw else None

tok = call("POST", "/api/v1/auth/token", {"username": "admin", "password": "documenta"})["accessToken"]
orgs = call("GET", "/api/v1/tenants/acme-plant/contractors", token=tok)
if not any((o.get("contractorOrgId") or o.get("ContractorOrgId")) == "ci-smoke-org" for o in orgs):
    raise SystemExit(f"Persisted contractor 'ci-smoke-org' missing after web container restart: {orgs}")

jwks_after = call("GET", "/.well-known/gate-jwks/acme-plant")
kids_after = [k.get("kid") for k in jwks_after.get("keys", [])]
if kids_after != kids_before:
    raise SystemExit(f"Tenant ES256 JWKS kid did not persist across restart: before={kids_before}, after={kids_after}")
PY

echo "✅ Chiseled container smoke gate passed (non-root UID ${WEB_IMAGE_USER}, health probes, Blazor static assets, console CLI, and MongoDB 8.0 restart persistence verified)."
