#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

NO_BUILD=0
QUIET=0
MIN_EXPECTED_TESTS=8

while [[ $# -gt 0 ]]; do
  case "$1" in
    --no-build)
      NO_BUILD=1
      shift
      ;;
    --quiet|-q)
      QUIET=1
      shift
      ;;
    *)
      echo "Usage: ./scripts/ci-integration.sh [--no-build] [--quiet|-q]" >&2
      exit 2
      ;;
  esac
done

PROJECT_NAME="documenta-it-$$"
COMPOSE_ARGS=(-p "$PROJECT_NAME" -f compose.yaml -f compose.ci.yaml)
STARTED_EPHEMERAL_MONGO=0
CONNECTED_NETWORK=""
SELF_CONTAINER_ID=""
WORK_DIR="$(mktemp -d)"

cleanup() {
  rm -rf "$WORK_DIR"
  if [[ -n "$CONNECTED_NETWORK" && -n "$SELF_CONTAINER_ID" ]]; then
    docker network disconnect -f "$CONNECTED_NETWORK" "$SELF_CONTAINER_ID" >/dev/null 2>&1 || true
  fi
  if [[ "$STARTED_EPHEMERAL_MONGO" -eq 1 ]]; then
    docker compose "${COMPOSE_ARGS[@]}" down -v --remove-orphans >/dev/null 2>&1 || true
  fi
}
trap cleanup EXIT

log() {
  if [[ "$QUIET" -eq 0 ]]; then
    echo "$@"
  fi
}

if [[ -z "${DOCUMENTA_MONGODB_URI:-}" ]]; then
  if ! command -v docker >/dev/null 2>&1; then
    echo "❌ FAILED: docker is required to start ephemeral MongoDB 8.0 when DOCUMENTA_MONGODB_URI is unset." >&2
    exit 1
  fi

  log "==> Starting ephemeral MongoDB 8.0 container ($PROJECT_NAME)"
  STARTED_EPHEMERAL_MONGO=1
  docker compose "${COMPOSE_ARGS[@]}" up -d --wait mongo >/dev/null

  if [[ -f /.dockerenv ]]; then
    SELF_CONTAINER_ID="$(hostname)"
    CONNECTED_NETWORK="${PROJECT_NAME}_documenta-net"
    docker network connect "$CONNECTED_NETWORK" "$SELF_CONTAINER_ID"
    MONGO_ADDR="mongo:27017"
  else
    MONGO_ADDR="$(docker compose "${COMPOSE_ARGS[@]}" port mongo 27017 | head -n 1 | tr -d '\r')"
    if [[ -z "$MONGO_ADDR" ]]; then
      echo "❌ FAILED: could not resolve dynamic host port for ephemeral MongoDB 8.0." >&2
      exit 1
    fi
  fi

  export DOCUMENTA_MONGODB_URI="mongodb://documenta:dev-only-password@${MONGO_ADDR}/?authSource=admin"
fi

TEST_ARGS=(
  dotnet test Documenta.Tests/Documenta.Tests.csproj
  --configuration Release
  --nologo
  --filter "Category=Integration"
  --verbosity normal
)
if [[ "$NO_BUILD" -eq 1 ]]; then
  TEST_ARGS+=(--no-build)
fi
TEST_ARGS+=(-- NUnit.Explicit=true)

log "==> Executing [Category(\"Integration\")] suite against MongoDB 8.0"
TEST_LOG="$WORK_DIR/integration.log"
if ! "${TEST_ARGS[@]}" >"$TEST_LOG" 2>&1; then
  echo "❌ FAILED: MongoDB 8.0 Integration test suite" >&2
  cat "$TEST_LOG" >&2
  exit 1
fi

if [[ "$QUIET" -eq 0 ]]; then
  cat "$TEST_LOG"
fi

PASSED_COUNT="$(python3 - "$TEST_LOG" <<'PY'
import re
import sys

text = open(sys.argv[1], encoding="utf-8", errors="replace").read()
m = re.search(r"Passed:\s*(\d+)", text)
if not m:
    m = re.search(r"Passed!\s*-\s*Failed:\s*0,\s*Passed:\s*(\d+)", text)
print(m.group(1) if m else "0")
PY
)"

if [[ "$PASSED_COUNT" -lt "$MIN_EXPECTED_TESTS" ]]; then
  echo "❌ FAILED: Zero-test / explicit-skip guard triggered (expected >= ${MIN_EXPECTED_TESTS} integration tests, ran ${PASSED_COUNT})." >&2
  cat "$TEST_LOG" >&2
  exit 1
fi

echo "✅ MongoDB 8.0 Integration suite passed (${PASSED_COUNT} integration tests verified)."
