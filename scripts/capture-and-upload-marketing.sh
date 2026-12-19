#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

NO_BUILD=0
UPLOAD=0
LOCALE="es-AR"
THEME="dark"
VIDEO_FILTER=""

while [[ $# -gt 0 ]]; do
  case "$1" in
    --no-build) NO_BUILD=1; shift ;;
    --upload-gdrive) UPLOAD=1; shift ;;
    --locale) LOCALE="$2"; shift 2 ;;
    --theme) THEME="$2"; shift 2 ;;
    --video) VIDEO_FILTER="$2"; shift 2 ;;
    *)
      echo "Usage: ./scripts/capture-and-upload-marketing.sh [--no-build] [--upload-gdrive] [--locale es-AR] [--theme dark] [--video VID-01]" >&2
      exit 2
      ;;
  esac
done

PROJECT_NAME="documenta-mkt-shots-$$"
COMPOSE_ARGS=(-p "$PROJECT_NAME" -f compose.yaml -f compose.ci.yaml)

cleanup() {
  docker compose "${COMPOSE_ARGS[@]}" down -v --remove-orphans >/dev/null 2>&1 || true
}
trap cleanup EXIT

if [[ "$NO_BUILD" -eq 0 ]]; then
  echo "==> Building chiseled web image for marketing screenshot capture"
  docker compose "${COMPOSE_ARGS[@]}" build web >/dev/null
fi

echo "==> Booting ephemeral DocumentaWeb stack ($PROJECT_NAME)"
docker compose "${COMPOSE_ARGS[@]}" up -d --wait mongo minio web >/dev/null

WEB_ADDR="$(docker compose "${COMPOSE_ARGS[@]}" port web 8080 | head -n 1 | tr -d '\r')"
BASE_URL="http://${WEB_ADDR}"

PY_ARGS=(
  python3 scripts/capture-marketing-screenshots.py
  --base-url "$BASE_URL"
  --locale "$LOCALE"
  --theme "$THEME"
)
if [[ -n "$VIDEO_FILTER" ]]; then
  PY_ARGS+=(--video "$VIDEO_FILTER")
fi
if [[ "$UPLOAD" -eq 1 ]]; then
  PY_ARGS+=(--upload-gdrive)
fi

"${PY_ARGS[@]}"
