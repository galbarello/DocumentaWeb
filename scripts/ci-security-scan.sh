#!/usr/bin/env bash
# DocumentaWeb — Container SBOM (CycloneDX) & CVE Vulnerability Scan Gate (Trivy / Syft)
# Produces CISO-ready SBOM & CVE artifacts for chiseled .NET 10 images (Mining / Enterprise compliance).
# Usage:
#   ./scripts/ci-security-scan.sh [--image <img:tag>] [--out-dir artifacts/security] [--strict]
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
OUT_DIR="$ROOT_DIR/artifacts/security"
STRICT=0
IMAGES=()

while [[ $# -gt 0 ]]; do
  case "$1" in
    --image) IMAGES+=("$2"); shift 2 ;;
    --out-dir) OUT_DIR="$2"; shift 2 ;;
    --strict) STRICT=1; shift ;;
    -h|--help)
      echo "Usage: $0 [--image <img:tag>]... [--out-dir <dir>] [--strict]"
      exit 0
      ;;
    *) echo "Unknown arg: $1" >&2; exit 2 ;;
  esac
done

if [[ ${#IMAGES[@]} -eq 0 ]]; then
  IMAGES=("documenta-web:ci" "documenta-console:ci")
fi

mkdir -p "$OUT_DIR"

TRIVY_IMAGE="${TRIVY_IMAGE:-aquasec/trivy:0.60.0}"
TRIVY_CACHE_VOL="${TRIVY_CACHE_VOL:-documenta-trivy-cache}"

run_trivy() {
  if command -v trivy >/dev/null 2>&1; then
    trivy "$@"
  else
    docker run --rm \
      -v /var/run/docker.sock:/var/run/docker.sock:ro \
      -v "$TRIVY_CACHE_VOL":/root/.cache/trivy \
      -v "$OUT_DIR":/out \
      "$TRIVY_IMAGE" "$@"
  fi
}

USE_HOST_TRIVY=0
if command -v trivy >/dev/null 2>&1; then
  USE_HOST_TRIVY=1
fi

EXIT_CODE=0
if [[ "$STRICT" -eq 1 ]]; then
  EXIT_CODE=1
fi

SCANNED=0
for img in "${IMAGES[@]}"; do
  if ! docker image inspect "$img" >/dev/null 2>&1; then
    echo "Skipping $img (not built locally — run Stage 3 ci-container-smoke.sh or docker build first)."
    continue
  fi

  safe_name="$(echo "$img" | tr '/:' '__')"
  sbom_file="$OUT_DIR/sbom-${safe_name}.cdx.json"
  cve_file="$OUT_DIR/cve-${safe_name}.json"

  if [[ "$USE_HOST_TRIVY" -eq 1 ]]; then
    sbom_out="$sbom_file"
    cve_out="$cve_file"
  else
    sbom_out="/out/sbom-${safe_name}.cdx.json"
    cve_out="/out/cve-${safe_name}.json"
  fi

  echo "=== [Security] Generating CycloneDX SBOM for $img ==="
  if command -v syft >/dev/null 2>&1; then
    syft "$img" -o "cyclonedx-json=${sbom_file}"
  else
    run_trivy image --quiet --format cyclonedx --output "$sbom_out" "$img"
  fi

  echo "=== [Security] Scanning $img for HIGH/CRITICAL CVEs (strict=${STRICT}) ==="
  run_trivy image \
    --quiet \
    --severity HIGH,CRITICAL \
    --ignore-unfixed \
    --exit-code "$EXIT_CODE" \
    --format json \
    --output "$cve_out" \
    "$img"

  SCANNED=$((SCANNED + 1))
done

if [[ "$SCANNED" -eq 0 ]]; then
  echo "No local images found to scan. Build images first (e.g. ./scripts/ci-container-smoke.sh)." >&2
  exit 1
fi

echo "✅ Container SBOM & CVE scan complete ($SCANNED image(s)) -> $OUT_DIR"
