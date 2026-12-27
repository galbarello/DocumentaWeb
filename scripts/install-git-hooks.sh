#!/usr/bin/env bash
set -euo pipefail

# Installs versioned .githooks/ and enables automatic pruning of deleted remote tracking refs.
git config core.hooksPath .githooks
git config fetch.prune true
echo "Configured core.hooksPath=.githooks and fetch.prune=true"
