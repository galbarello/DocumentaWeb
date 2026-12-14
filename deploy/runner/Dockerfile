# syntax=docker/dockerfile:1
# Ephemeral self-hosted GitHub Actions runner for DocumentaWeb (linux/arm64 + linux/amd64).
# Preloads .NET 10 SDK, Python 3, Docker CLI + Compose v2, and GitHub actions-runner.

FROM mcr.microsoft.com/dotnet/sdk:10.0-noble

ARG RUNNER_VERSION=2.322.0
ARG TARGETARCH

ENV DEBIAN_FRONTEND=noninteractive \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1

RUN apt-get update && apt-get install -y --no-install-recommends \
      ca-certificates \
      curl \
      docker.io \
      docker-buildx \
      docker-compose-v2 \
      git \
      gosu \
      jq \
      libicu74 \
      python3 \
    && rm -rf /var/lib/apt/lists/*

RUN useradd --create-home --shell /bin/bash --uid 1001 runner \
    && mkdir -p /home/runner/actions-runner

WORKDIR /home/runner/actions-runner

RUN set -eux; \
    case "${TARGETARCH:-amd64}" in \
      arm64) RUNNER_ARCH="arm64" ;; \
      amd64) RUNNER_ARCH="x64" ;; \
      *) echo "Unsupported TARGETARCH: ${TARGETARCH}" >&2; exit 1 ;; \
    esac; \
    curl -fsSL "https://github.com/actions/runner/releases/download/v${RUNNER_VERSION}/actions-runner-linux-${RUNNER_ARCH}-${RUNNER_VERSION}.tar.gz" \
      | tar -xz -C /home/runner/actions-runner; \
    chown -R runner:runner /home/runner

COPY deploy/runner/entrypoint.sh /usr/local/bin/runner-entrypoint.sh
RUN chmod +x /usr/local/bin/runner-entrypoint.sh

ENTRYPOINT ["/usr/local/bin/runner-entrypoint.sh"]
