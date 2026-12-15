#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

BRANCH="master"
MODE="apply"
REQUIRED_CONTEXT="ci/pre-merge-gate"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --branch)
      BRANCH="$2"
      shift 2
      ;;
    --dry-run)
      MODE="dry-run"
      shift
      ;;
    --verify)
      MODE="verify"
      shift
      ;;
    *)
      echo "Usage: ./scripts/setup-branch-protection.sh [--branch master] [--dry-run|--verify]" >&2
      exit 2
      ;;
  esac
done

REMOTE_URL="$(git config --get remote.origin.url || true)"
REPO_SLUG="$(python3 - "$REMOTE_URL" <<'PY'
import re
import sys

url = sys.argv[1].strip()
m = re.search(r"github\.com[:/]([^/]+/[^/.]+)(?:\.git)?$", url)
print(m.group(1) if m else "")
PY
)"

if [[ -z "$REPO_SLUG" ]]; then
  echo "❌ FAILED: Could not parse GitHub owner/repo from remote.origin.url ('${REMOTE_URL}')." >&2
  exit 1
fi

if [[ "$MODE" == "verify" ]]; then
  gh api "repos/${REPO_SLUG}/branches/${BRANCH}/protection" \
    --jq '{branch: "'"$BRANCH"'", enforce_admins: .enforce_admins.enabled, strict_status: .required_status_checks.strict, required_contexts: .required_status_checks.contexts, allow_force_pushes: .allow_force_pushes.enabled, allow_deletions: .allow_deletions.enabled}'
  exit 0
fi

PAYLOAD="$(cat <<JSON
{
  "required_status_checks": {
    "strict": true,
    "contexts": ["${REQUIRED_CONTEXT}"]
  },
  "enforce_admins": true,
  "required_pull_request_reviews": null,
  "restrictions": null,
  "allow_force_pushes": false,
  "allow_deletions": false,
  "required_conversation_resolution": true
}
JSON
)"

if [[ "$MODE" == "dry-run" ]]; then
  echo "Target: PUT repos/${REPO_SLUG}/branches/${BRANCH}/protection"
  echo "$PAYLOAD"
  exit 0
fi

echo "==> Applying pre-merge branch protection on ${REPO_SLUG}:${BRANCH} (requiring '${REQUIRED_CONTEXT}')"
gh api \
  --method PUT \
  -H "Accept: application/vnd.github+json" \
  "repos/${REPO_SLUG}/branches/${BRANCH}/protection" \
  --input - <<<"$PAYLOAD" >/dev/null

echo "✅ Branch protection active on ${REPO_SLUG}:${BRANCH} (strict status check '${REQUIRED_CONTEXT}', admins enforced, force-push & deletion blocked)."
