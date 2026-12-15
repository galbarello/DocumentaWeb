#!/usr/bin/env python3
import json
import os
import re
import subprocess
import sys


REQUIRED_CI_CONTEXT = "ci/pre-merge-gate"


def git_output(path: str, *args: str) -> str:
    try:
        out = subprocess.check_output(
            ["git", "-C", path, *args],
            stderr=subprocess.DEVNULL,
            text=True,
            timeout=3,
        )
        return out.strip()
    except Exception:
        return ""


def current_branch(path: str) -> str:
    return git_output(path, "rev-parse", "--abbrev-ref", "HEAD")


def has_local_ci_stamp(cwd: str, sha: str) -> bool:
    if not sha:
        return False
    git_dir = git_output(cwd, "rev-parse", "--git-dir")
    if not git_dir:
        return False
    if not os.path.isabs(git_dir):
        git_dir = os.path.join(cwd, git_dir)
    stamp_path = os.path.join(git_dir, "ci-passed", sha)
    return os.path.isfile(stamp_path)


def extract_pr_selector(tokens: list[str]) -> str:
    # Find arguments after 'gh pr merge' ignoring flags and flag arguments
    try:
        merge_idx = tokens.index("merge")
    except ValueError:
        return ""
    skip_next = False
    flags_with_value = {"-R", "--repo", "-t", "--subject", "-b", "--body", "-F", "--body-file", "--match-head-commit"}
    for tok in tokens[merge_idx + 1 :]:
        if skip_next:
            skip_next = False
            continue
        if tok in flags_with_value:
            skip_next = True
            continue
        if tok.startswith("-"):
            continue
        return tok
    return ""


def check_pr_ci_passed(cwd: str, selector: str) -> tuple[bool, str]:
    cmd = ["gh", "pr", "view"]
    if selector:
        cmd.append(selector)
    cmd.extend(["--json", "headRefOid,statusCheckRollup"])

    try:
        raw = subprocess.check_output(
            cmd,
            cwd=cwd,
            stderr=subprocess.DEVNULL,
            text=True,
            timeout=6,
        )
        data = json.loads(raw)
        head_sha = (data.get("headRefOid") or "").strip()
        if head_sha and has_local_ci_stamp(cwd, head_sha):
            return True, head_sha

        for item in data.get("statusCheckRollup") or []:
            ctx = item.get("context") or item.get("name") or ""
            state = (item.get("state") or item.get("conclusion") or "").upper()
            if ctx == REQUIRED_CI_CONTEXT and state == "SUCCESS":
                return True, head_sha
        return False, head_sha
    except Exception:
        # Fallback when offline or sandboxed: allow only if merging current branch with clean local HEAD stamp
        if not selector:
            head_sha = git_output(cwd, "rev-parse", "HEAD")
            dirty = git_output(cwd, "status", "--porcelain")
            if head_sha and not dirty and has_local_ci_stamp(cwd, head_sha):
                return True, head_sha
            return False, head_sha
        return False, ""


def deny(reason: str) -> None:
    print(json.dumps({"decision": "deny", "reason": reason}))
    sys.exit(0)


def main() -> None:
    try:
        payload = json.load(sys.stdin)
    except Exception:
        return

    tool_call = payload.get("toolCall") or {}
    args = tool_call.get("args") or {}
    cmd = args.get("CommandLine") or ""
    cwd = payload.get("cwd") or "."

    if not cmd:
        return

    protected = {"master", "main"}
    segments = re.split(r"(?:&&|\|\||;|\n)", cmd)

    cmd_prefix = r"^(?:[A-Za-z_][A-Za-z0-9_]*=\S+\s+)*"
    for seg in segments:
        seg = seg.strip().lstrip("(").strip()
        if not seg:
            continue

        # 1. Block direct git push targeting master or main
        if re.search(cmd_prefix + r"git\b(?:\s+-\S+(?:\s+\S+)?)*\s+push\b", seg):
            tokens = seg.split()
            for tok in tokens:
                if re.match(r"^(?:\+)?(?:[^:]*:)?(?:refs/heads/)?(?:master|main)$", tok):
                    deny(
                        "Blocked by DocumentaWeb branch-guard hook: never push directly to 'master' or 'main'. "
                        "Push to a feature branch and open a Pull Request instead."
                    )
            branch = current_branch(cwd)
            if branch in protected and len(tokens) <= 3:
                deny(
                    f"Blocked by DocumentaWeb branch-guard hook: current branch is '{branch}'. "
                    "Create a feature branch and open a Pull Request instead of pushing to a protected branch."
                )

        # 2. Block direct git commit while checked out on master or main
        if re.search(cmd_prefix + r"git\b(?:\s+-\S+(?:\s+\S+)?)*\s+commit\b", seg):
            branch = current_branch(cwd)
            if branch in protected:
                deny(
                    f"Blocked by DocumentaWeb branch-guard hook: never commit directly on '{branch}'. "
                    "Create a feature branch (e.g. `git checkout -b feat/<slug> origin/master`) first."
                )

        # 3. Require pre-merge CI gate ('ci/pre-merge-gate') before merging any Pull Request
        if re.search(cmd_prefix + r"gh\s+pr\s+merge\b", seg):
            tokens = seg.split()
            if "--admin" in tokens:
                deny(
                    "Blocked by DocumentaWeb pre-merge CI guard: never bypass branch protection with "
                    "'gh pr merge --admin'. Run './scripts/ci-local.sh --report-github' first."
                )
            selector = extract_pr_selector(tokens)
            passed, sha = check_pr_ci_passed(cwd, selector)
            if not passed:
                short_sha = sha[:7] if sha else "HEAD"
                deny(
                    f"Blocked by DocumentaWeb pre-merge CI guard: commit {short_sha} has not passed "
                    f"'{REQUIRED_CI_CONTEXT}'. Run './scripts/ci-local.sh --report-github' (or wait for the "
                    "local self-hosted runner check to pass) before merging."
                )


if __name__ == "__main__":
    main()
