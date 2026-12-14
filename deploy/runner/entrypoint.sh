#!/usr/bin/env bash
set -euo pipefail

: "${GH_REPO:?GH_REPO must be set (e.g. galbarello/DocumentaWeb)}"
: "${GH_RUNNER_PAT:?GH_RUNNER_PAT must be set (Fine-Grained PAT with Administration: Read & Write on GH_REPO)}"

RUNNER_NAME="${RUNNER_NAME:-documenta-local-$(hostname)}"
RUNNER_LABELS="${RUNNER_LABELS:-self-hosted,documenta-local}"
RUNNER_WORKDIR="${RUNNER_WORKDIR:-_work}"

# Grant non-root 'runner' user access to the mounted host Docker socket (macOS Docker Desktop & Linux)
if [[ -S /var/run/docker.sock ]]; then
  SOCK_GID="$(stat -c '%g' /var/run/docker.sock)"
  if [[ "$SOCK_GID" == "0" ]]; then
    chmod g+rw /var/run/docker.sock 2>/dev/null || chmod 666 /var/run/docker.sock 2>/dev/null || true
    usermod -aG root runner
  else
    if ! getent group "$SOCK_GID" >/dev/null 2>&1; then
      groupadd -g "$SOCK_GID" hostdocker
    fi
    GROUP_NAME="$(getent group "$SOCK_GID" | cut -d: -f1)"
    usermod -aG "$GROUP_NAME" runner
  fi
fi

cd /home/runner/actions-runner
chown -R runner:runner "/home/runner/actions-runner/${RUNNER_WORKDIR}" 2>/dev/null || true

fetch_token() {
  local endpoint="$1"
  curl -fsSL \
    -X POST \
    -H "Accept: application/vnd.github+json" \
    -H "Authorization: Bearer ${GH_RUNNER_PAT}" \
    -H "X-GitHub-Api-Version: 2022-11-28" \
    "https://api.github.com/repos/${GH_REPO}/actions/runners/${endpoint}" \
    | jq -er '.token'
}

STOP_REQUESTED=0
deregister() {
  STOP_REQUESTED=1
  echo "==> Signal received; deregistering ephemeral runner '${RUNNER_NAME}' from ${GH_REPO}..."
  if REMOVE_TOKEN="$(fetch_token remove-token 2>/dev/null)"; then
    gosu runner ./config.sh remove --token "$REMOVE_TOKEN" || true
  fi
  exit 0
}
trap deregister SIGINT SIGTERM

echo "==> Starting DocumentaWeb ephemeral local GitHub Actions runner for ${GH_REPO} (labels: ${RUNNER_LABELS})"

while [[ "$STOP_REQUESTED" -eq 0 ]]; do
  rm -rf "/home/runner/actions-runner/${RUNNER_WORKDIR}"/* 2>/dev/null || true
  mkdir -p "/home/runner/actions-runner/${RUNNER_WORKDIR}"
  chown -R runner:runner "/home/runner/actions-runner/${RUNNER_WORKDIR}"

  REG_TOKEN="$(fetch_token registration-token)"
  gosu runner ./config.sh \
    --unattended \
    --url "https://github.com/${GH_REPO}" \
    --token "$REG_TOKEN" \
    --name "$RUNNER_NAME" \
    --labels "$RUNNER_LABELS" \
    --work "$RUNNER_WORKDIR" \
    --ephemeral \
    --replace

  # Run exactly one job in ephemeral mode, then re-register with a clean workspace
  gosu runner ./run.sh || true
  sleep 2
done
