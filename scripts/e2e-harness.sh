#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

AI_MODE="mock"
PHASE_FILTER=""
NO_BUILD=0
KEEP_UP=0
QUIET=0

while [[ $# -gt 0 ]]; do
  case "$1" in
    --ai-mode)
      AI_MODE="$2"
      shift 2
      ;;
    --phase)
      PHASE_FILTER="$2"
      shift 2
      ;;
    --no-build)
      NO_BUILD=1
      shift
      ;;
    --keep-up)
      KEEP_UP=1
      shift
      ;;
    --quiet|-q)
      QUIET=1
      shift
      ;;
    *)
      echo "Usage: ./scripts/e2e-harness.sh [--phase <id>] [--ai-mode mock|ollama|live] [--no-build] [--keep-up] [--quiet|-q]" >&2
      exit 2
      ;;
  esac
done

PROJECT_NAME="documenta-e2e-$$"
COMPOSE_FILES=(-f compose.yaml -f compose.ci.yaml -f compose.e2e.yaml)
if [[ "$AI_MODE" == "ollama" ]]; then
  COMPOSE_FILES+=(-f compose.ai.yaml)
fi
COMPOSE_ARGS=(-p "$PROJECT_NAME" "${COMPOSE_FILES[@]}")
CONNECTED_NETWORK=""
SELF_CONTAINER_ID=""

cleanup() {
  if [[ -n "$CONNECTED_NETWORK" && -n "$SELF_CONTAINER_ID" ]]; then
    docker network disconnect -f "$CONNECTED_NETWORK" "$SELF_CONTAINER_ID" >/dev/null 2>&1 || true
  fi
  if [[ "$KEEP_UP" -eq 0 ]]; then
    docker compose "${COMPOSE_ARGS[@]}" down -v --remove-orphans >/dev/null 2>&1 || true
  fi
}
trap cleanup EXIT

log() {
  if [[ "$QUIET" -eq 0 ]]; then
    echo "$@"
  fi
}

if [[ "$NO_BUILD" -eq 0 ]]; then
  log "==> Building chiseled web image for mounted E2E stack"
  docker compose "${COMPOSE_ARGS[@]}" build web >/dev/null
fi

log "==> Booting mounted E2E stack ($PROJECT_NAME, ai-mode=$AI_MODE)"
docker compose "${COMPOSE_ARGS[@]}" up -d --wait mongo minio mock-ai web >/dev/null

if [[ -f /.dockerenv ]]; then
  SELF_CONTAINER_ID="$(hostname)"
  CONNECTED_NETWORK="${PROJECT_NAME}_documenta-net"
  docker network connect "$CONNECTED_NETWORK" "$SELF_CONTAINER_ID"
  BASE_URL="http://web:8080"
  MOCK_AI_URL="http://mock-ai:8090"
else
  WEB_ADDR="$(docker compose "${COMPOSE_ARGS[@]}" port web 8080 | head -n 1 | tr -d '\r')"
  MOCK_ADDR="$(docker compose "${COMPOSE_ARGS[@]}" port mock-ai 8090 | head -n 1 | tr -d '\r')"
  BASE_URL="http://${WEB_ADDR}"
  MOCK_AI_URL="http://${MOCK_ADDR}"
fi

AI_PROVIDER="${E2E_AI_PROVIDER:-Ollama}"
AI_MODEL="${E2E_AI_MODEL:-documenta-ocr}"
AI_ENDPOINT_INTERNAL="${E2E_AI_ENDPOINT:-http://mock-ai:8090}"
if [[ "$AI_MODE" == "ollama" ]]; then
  AI_PROVIDER="Ollama"
  AI_ENDPOINT_INTERNAL="${E2E_AI_ENDPOINT:-http://ai-model:11434}"
elif [[ "$AI_MODE" == "live" ]]; then
  AI_PROVIDER="${E2E_AI_PROVIDER:-Gemini}"
  AI_MODEL="${E2E_AI_MODEL:-gemini-2.5-flash}"
  AI_ENDPOINT_INTERNAL="${E2E_AI_ENDPOINT:-}"
fi

PY_ARGS=(
  python3 e2e/run_e2e.py
  --base-url "$BASE_URL"
  --mock-ai-url "$MOCK_AI_URL"
  --ai-mode "$AI_MODE"
  --ai-provider "$AI_PROVIDER"
  --ai-model "$AI_MODEL"
  --ai-endpoint-internal "$AI_ENDPOINT_INTERNAL"
  --compose-project "$PROJECT_NAME"
)
if [[ -n "$PHASE_FILTER" ]]; then
  PY_ARGS+=(--phase "$PHASE_FILTER")
fi
if [[ "$QUIET" -eq 1 ]]; then
  PY_ARGS+=(--quiet)
fi

"${PY_ARGS[@]}"
