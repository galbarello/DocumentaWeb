#!/usr/bin/env bash
set -euo pipefail

# Safely removes local and remote branches already merged into origin/master.
# Protected branches (master, main, net40, current branch, and any branch with an open PR) are never deleted.
#
# Usage:
#   ./scripts/cleanup-merged-branches.sh                          # dry-run (default)
#   ./scripts/cleanup-merged-branches.sh --apply                  # delete merged local + remote branches
#   ./scripts/cleanup-merged-branches.sh --local-only --apply     # fast local-only cleanup (incl. [gone] upstreams)

APPLY=0
LOCAL_ONLY=0
NO_FETCH=0
QUIET=0

for arg in "$@"; do
  case "$arg" in
    --apply) APPLY=1 ;;
    --local-only) LOCAL_ONLY=1 ;;
    --no-fetch) NO_FETCH=1 ;;
    --quiet) QUIET=1 ;;
    -h|--help)
      echo "Usage: ./scripts/cleanup-merged-branches.sh [--apply] [--local-only] [--no-fetch] [--quiet]"
      exit 0
      ;;
    *)
      echo "Unknown option: $arg" >&2
      echo "Usage: ./scripts/cleanup-merged-branches.sh [--apply] [--local-only] [--no-fetch] [--quiet]" >&2
      exit 2
      ;;
  esac
done

log() {
  if [[ "$QUIET" -eq 0 ]]; then
    echo "$@"
  fi
}

if [[ "$NO_FETCH" -eq 0 ]]; then
  git fetch --prune origin >/dev/null 2>&1 || true
fi
CURRENT_BRANCH="$(git rev-parse --abbrev-ref HEAD)"

OPEN_PR_BRANCHES=""
if [[ "$LOCAL_ONLY" -eq 0 ]] && command -v gh >/dev/null 2>&1; then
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
while IFS='|' read -r branch track; do
  branch="${branch#"${branch%%[![:space:]]*}"}"
  [[ -z "$branch" ]] && continue
  if is_protected "$branch"; then
    continue
  fi
  if git merge-base --is-ancestor "$branch" origin/master 2>/dev/null || [[ "$track" == "[gone]" ]]; then
    if [[ "$APPLY" -eq 1 ]]; then
      git branch -D "$branch" >/dev/null 2>&1 || true
      log "[DELETED LOCAL] $branch"
    else
      log "[DRY-RUN LOCAL] $branch"
    fi
    LOCAL_COUNT=$((LOCAL_COUNT + 1))
  fi
done < <(git for-each-ref --format='%(refname:short)|%(upstream:track)' refs/heads/)

REMOTE_COUNT=0
if [[ "$LOCAL_ONLY" -eq 0 ]]; then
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
      log "[DELETED REMOTE] $short"
    else
      log "[DRY-RUN REMOTE] $short"
    fi
    REMOTE_COUNT=$((REMOTE_COUNT + 1))
  done < <(git branch -r --merged origin/master)
fi

log "Summary: local=$LOCAL_COUNT, remote=$REMOTE_COUNT (apply=$APPLY)"
