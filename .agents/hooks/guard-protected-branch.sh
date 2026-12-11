#!/usr/bin/env python3
import json
import re
import subprocess
import sys


def current_branch(path: str) -> str:
    try:
        out = subprocess.check_output(
            ["git", "-C", path, "rev-parse", "--abbrev-ref", "HEAD"],
            stderr=subprocess.DEVNULL,
            text=True,
        )
        return out.strip()
    except Exception:
        return ""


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

    for seg in segments:
        seg = seg.strip()
        if not seg:
            continue

        # 1. Block direct git push targeting master or main
        if re.search(r"\bgit\b(?:\s+-\S+(?:\s+\S+)?)*\s+push\b", seg):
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
        if re.search(r"\bgit\b(?:\s+-\S+(?:\s+\S+)?)*\s+commit\b", seg):
            branch = current_branch(cwd)
            if branch in protected:
                deny(
                    f"Blocked by DocumentaWeb branch-guard hook: never commit directly on '{branch}'. "
                    "Create a feature branch (e.g. `git checkout -b feat/<slug> origin/master`) first."
                )


if __name__ == "__main__":
    main()
