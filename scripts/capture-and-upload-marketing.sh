#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

NO_BUILD=0
UPLOAD=0
RENDER_VIDEOS=0
PUBLISH_VIDEOS=0
AUTO_MODE=0
LOCALE="es-AR"
THEME="dark"
VIDEO_FILTER=""

while [[ $# -gt 0 ]]; do
  case "$1" in
    --no-build) NO_BUILD=1; shift ;;
    --upload-gdrive) UPLOAD=1; shift ;;
    --render-videos) RENDER_VIDEOS=1; shift ;;
    --publish-videos) RENDER_VIDEOS=1; PUBLISH_VIDEOS=1; shift ;;
    --auto) AUTO_MODE=1; shift ;;
    --locale) LOCALE="$2"; shift 2 ;;
    --theme) THEME="$2"; shift 2 ;;
    --video) VIDEO_FILTER="$2"; shift 2 ;;
    *)
      echo "Usage: ./scripts/capture-and-upload-marketing.sh [--no-build] [--auto] [--upload-gdrive] [--render-videos] [--publish-videos] [--locale es-AR] [--theme dark] [--video VID-01]" >&2
      exit 2
      ;;
  esac
done

if [[ "$AUTO_MODE" -eq 1 ]]; then
  if python3 scripts/check-marketing-videos-stale.py >/dev/null 2>&1; then
    echo "==> Marketing videos are up to date; skipping capture & render."
    exit 0
  fi
  RENDER_VIDEOS=1
  if command -v gdrive >/dev/null 2>&1 && gdrive account current >/dev/null 2>&1; then
    UPLOAD=1
    PUBLISH_VIDEOS=1
  fi
fi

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

if [[ "$RENDER_VIDEOS" -eq 1 ]]; then
  echo "==> Rendering marketing videos via containerized video-studio"
  RENDER_ARGS=(--locale "$LOCALE")
  if [[ -n "$VIDEO_FILTER" ]]; then
    RENDER_ARGS+=(--video "$VIDEO_FILTER")
  fi
  docker compose -f compose.marketing.yaml --profile tools run --rm video-studio "${RENDER_ARGS[@]}"
fi

if [[ "$PUBLISH_VIDEOS" -eq 1 ]]; then
  echo "==> Publishing rendered MP4s to Google Drive and syncing site/data/videos.json"
  PUB_ARGS=(python3 scripts/publish-marketing-videos.py)
  if [[ -n "$VIDEO_FILTER" ]]; then
    PUB_ARGS+=(--video "$VIDEO_FILTER")
  fi
  "${PUB_ARGS[@]}"
fi
