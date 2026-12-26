#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

QUICK=0
WITH_PERF=0
QUIET=0
REPORT_GITHUB="auto"
ALLOW_DIRTY=0
STATUS_CONTEXT="ci/pre-merge-gate"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --quick)
      QUICK=1
      shift
      ;;
    --with-perf)
      WITH_PERF=1
      shift
      ;;
    --quiet|-q)
      QUIET=1
      shift
      ;;
    --report-github)
      REPORT_GITHUB="yes"
      shift
      ;;
    --no-report-github)
      REPORT_GITHUB="no"
      shift
      ;;
    --allow-dirty)
      ALLOW_DIRTY=1
      shift
      ;;
    *)
      echo "Usage: ./scripts/ci-local.sh [--quick] [--with-perf] [--quiet|-q] [--report-github|--no-report-github] [--allow-dirty]" >&2
      exit 2
      ;;
  esac
done

HEAD_SHA="$(git rev-parse HEAD)"
BRANCH_NAME="$(git rev-parse --abbrev-ref HEAD)"
IS_DIRTY=0
if [[ -n "$(git status --porcelain)" ]]; then
  IS_DIRTY=1
fi

if [[ "$IS_DIRTY" -eq 1 && "$ALLOW_DIRTY" -eq 0 && "$REPORT_GITHUB" == "yes" ]]; then
  echo "❌ FAILED: Working tree has uncommitted changes; commit changes before reporting '${STATUS_CONTEXT}' status for ${HEAD_SHA:0:7}." >&2
  exit 1
fi

resolve_repo_slug() {
  local remote_url
  remote_url="$(git config --get remote.origin.url || true)"
  python3 - "$remote_url" <<'PY'
import re
import sys

url = sys.argv[1].strip()
m = re.search(r"github\.com[:/]([^/]+/[^/.]+)(?:\.git)?$", url)
print(m.group(1) if m else "")
PY
}

REPO_SLUG="$(resolve_repo_slug)"

should_report_github() {
  if [[ "$QUICK" -eq 1 || "$IS_DIRTY" -eq 1 ]]; then
    return 1
  fi
  if [[ "$REPORT_GITHUB" == "no" || -z "$REPO_SLUG" ]] || ! command -v gh >/dev/null 2>&1; then
    return 1
  fi
  if [[ "$REPORT_GITHUB" == "yes" ]]; then
    return 0
  fi
  # Auto-report only if HEAD commit already exists on origin
  if git branch -r --contains "$HEAD_SHA" 2>/dev/null | grep -q 'origin/'; then
    return 0
  fi
  return 1
}

post_github_status() {
  local state="$1"
  local description="$2"
  if ! should_report_github; then
    return 0
  fi
  gh api \
    --method POST \
    "repos/${REPO_SLUG}/statuses/${HEAD_SHA}" \
    -f state="$state" \
    -f context="$STATUS_CONTEXT" \
    -f description="$description" >/dev/null 2>&1 || {
      if [[ "$REPORT_GITHUB" == "yes" ]]; then
        echo "⚠️  Could not post GitHub commit status '${STATUS_CONTEXT}' to ${REPO_SLUG}@${HEAD_SHA:0:7}." >&2
        return 1
      fi
    }
}

START_EPOCH="$(date +%s)"
QUIET_ARGS=()
if [[ "$QUIET" -eq 1 ]]; then
  QUIET_ARGS+=(--quiet)
fi

on_failure() {
  local exit_code=$?
  if [[ $exit_code -ne 0 ]]; then
    post_github_status "failure" "Local pre-merge CI failed on ${BRANCH_NAME}" || true
  fi
}
trap on_failure EXIT

post_github_status "pending" "Running local pre-merge CI pipeline on ${BRANCH_NAME}"

echo "=== [Stage 1/3] Build, Unit/bUnit Coverage, Code Health (>= 0.95) & Compose Validation ==="
./scripts/checks.sh ${QUIET_ARGS[@]+"${QUIET_ARGS[@]}"}

echo "=== [Stage 2/3] Ephemeral MongoDB 8.0 Integration Suite ==="
./scripts/ci-integration.sh --no-build ${QUIET_ARGS[@]+"${QUIET_ARGS[@]}"}

if [[ "$QUICK" -eq 0 ]]; then
  echo "=== [Stage 3/4] Chiseled Container Build & Runtime Persistence Smoke Gate ==="
  ./scripts/ci-container-smoke.sh ${QUIET_ARGS[@]+"${QUIET_ARGS[@]}"}

  echo "=== [Stage 4/4] Phase-Mounted E2E Functional & OCR/AI Fidelity Harness ==="
  ./scripts/e2e-harness.sh --no-build ${QUIET_ARGS[@]+"${QUIET_ARGS[@]}"}
else
  echo "=== [Stage 3-4/4] Skipped (--quick mode; merge stamp not recorded) ==="
fi

if [[ "$WITH_PERF" -eq 1 ]]; then
  echo "=== [Stage 5/5] k6 Performance Regression Gate ==="
  ./perf/scripts/run-perf-suite.sh --quick
fi

python3 scripts/check-marketing-videos-stale.py || {
  if [[ "${AUTO_REFRESH_VIDEOS:-0}" == "1" ]]; then
    ./scripts/capture-and-upload-marketing.sh --no-build --auto
  fi
}

ELAPSED="$(( $(date +%s) - START_EPOCH ))"

if [[ "$QUICK" -eq 0 && "$IS_DIRTY" -eq 0 ]]; then
  STAMP_DIR="$(git rev-parse --git-dir)/ci-passed"
  mkdir -p "$STAMP_DIR"
  python3 - "$STAMP_DIR/$HEAD_SHA" "$HEAD_SHA" "$BRANCH_NAME" "$ELAPSED" "$WITH_PERF" <<'PY'
import datetime
import json
import sys

path, sha, branch, elapsed, with_perf = sys.argv[1:]
payload = {
    "sha": sha,
    "branch": branch,
    "passedAtUtc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
    "elapsedSeconds": int(elapsed),
    "stages": ["checks", "mongo-integration", "container-smoke", "e2e-ocr-ai"] + (["perf-regression"] if with_perf == "1" else []),
}
with open(path, "w", encoding="utf-8") as fh:
    json.dump(payload, fh, indent=2)
PY
  post_github_status "success" "All local pre-merge CI stages passed in ${ELAPSED}s"
  echo "✅ Pre-merge CI pipeline PASSED in ${ELAPSED}s (stamped ${HEAD_SHA:0:7})."
else
  echo "✅ Local CI run PASSED in ${ELAPSED}s (${QUICK:+quick mode}${IS_DIRTY:+ dirty working tree} — commit clean HEAD and run full './scripts/ci-local.sh' before merge)."
fi
