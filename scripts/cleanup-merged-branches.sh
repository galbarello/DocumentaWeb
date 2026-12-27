#!/usr/bin/env bash
set -euo pipefail

# Safely removes local and remote branches already merged into origin/master.
# Protected branches (master, main, net40, current branch, and any branch with an open PR) are never deleted.
#
# Usage:
#   ./scripts/cleanup-merged-branches.sh           # dry-run (default)
#   ./scripts/cleanup-merged-branches.sh --apply     # delete merged local + remote branches

APPLY=0
if [[ "${1:-}" == "--apply" ]]; then
  APPLY=1
elif [[ -n "${1:-}" ]]; then
  echo "Usage: ./scripts/cleanup-merged-branches.sh [--apply]" >&2
  exit 2
fi

git fetch --prune origin >/dev/null
CURRENT_BRANCH="$(git rev-parse --abbrev-ref HEAD)"

OPEN_PR_BRANCHES=""
if command -v gh >/dev/null 2>&1; then
  OPEN_PR_BRANCHES="$(gh pr list --state open --json headRefName --jq '.[].headRefName' 2>/dev/null || true)"
fi

is_protected() {
  local b="$1"
  case "$b" in
    master|main|net40|"$CURRENT_BRANCH") return 0 ;;
  esac
  if [[ -n "$OPEN_PR_BRANCHES" ]] && grep -qxF "$b" <<< "$OPEN_PR_BRANCHES"; then
    return 0
  fi
  return 1
}

LOCAL_COUNT=0
while IFS= read -r branch; do
  branch="${branch#"${branch%%[![:space:]]*}"}"
  [[ -z "$branch" ]] && continue
  if is_protected "$branch"; then
    continue
  fi
  if git merge-base --is-ancestor "$branch" origin/master 2>/dev/null; then
    if [[ "$APPLY" -eq 1 ]]; then
      git branch -D "$branch" >/dev/null 2>&1 || true
      echo "[DELETED LOCAL] $branch"
    else
      echo "[DRY-RUN LOCAL] $branch"
    fi
    LOCAL_COUNT=$((LOCAL_COUNT + 1))
  fi
done < <(git for-each-ref --format='%(refname:short)' refs/heads/)

REMOTE_COUNT=0
while IFS= read -r rbranch; do
  rbranch="${rbranch#"${rbranch%%[![:space:]]*}"}"
  [[ -z "$rbranch" ]] && continue
  [[ "$rbranch" == "origin/HEAD"* ]] && continue
  short="${rbranch#origin/}"
  if is_protected "$short"; then
    continue
  fi
  if [[ "$APPLY" -eq 1 ]]; then
    git push origin --delete "$short" >/dev/null 2>&1 || true
    echo "[DELETED REMOTE] $short"
  else
    echo "[DRY-RUN REMOTE] $short"
  fi
  REMOTE_COUNT=$((REMOTE_COUNT + 1))
done < <(git branch -r --merged origin/master)

echo "Summary: local=$LOCAL_COUNT, remote=$REMOTE_COUNT (apply=$APPLY)"
