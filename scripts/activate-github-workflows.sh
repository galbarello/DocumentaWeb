#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

if ! command -v gh >/dev/null 2>&1; then
  echo "❌ FAILED: GitHub CLI ('gh') is required." >&2
  exit 1
fi

AUTH_STATUS="$(gh auth status 2>&1 || true)"
if ! echo "$AUTH_STATUS" | grep -q "workflow"; then
  echo "❌ Current GitHub token does not list the 'workflow' OAuth scope." >&2
  echo "   Run: gh auth refresh -h github.com -s workflow" >&2
  echo "   Then re-run: ./scripts/activate-github-workflows.sh" >&2
  exit 1
fi

mkdir -p .github/workflows
cp docs/workflows/ci.yml .github/workflows/ci.yml
cp docs/workflows/docker-publish.yml .github/workflows/docker-publish.yml

echo "✅ Copied docs/workflows/{ci,docker-publish}.yml -> .github/workflows/."
echo "   Commit on a feature branch, run './scripts/ci-local.sh --report-github', and open a PR."
