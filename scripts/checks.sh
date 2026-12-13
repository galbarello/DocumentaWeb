#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

COVERAGE_DIR="$(mktemp -d)"
trap 'rm -rf "$COVERAGE_DIR"' EXIT

echo "==> 1/5 Restoring NuGet packages (with NuGet vulnerability audit)"
dotnet restore Documenta.slnx

echo "==> 2/5 Building solution in Release configuration (AnalysisLevel=latest-recommended, TreatWarningsAsErrors=true)"
dotnet build Documenta.slnx --no-restore --configuration Release

echo "==> 3/5 Running NUnit + bUnit test suite with Coverlet code coverage"
dotnet test Documenta.slnx \
  --no-build \
  --configuration Release \
  --settings coverlet.runsettings \
  --collect:"XPlat Code Coverage" \
  --results-directory "$COVERAGE_DIR" \
  --verbosity minimal

COVERAGE_XML="$(find "$COVERAGE_DIR" -name 'coverage.cobertura.xml' | head -n 1)"

echo "==> 4/5 Evaluating deterministic Code Health Gate (>= 0.95, Domain+Infra >= 85%, Console+Web >= 75%)"
python3 scripts/code-health-gate.py \
  --coverage-xml "$COVERAGE_XML" \
  --min-score 0.95 \
  --min-dim 0.85 \
  --min-domain-infra-cov 85 \
  --min-rest-cov 75

if command -v docker >/dev/null 2>&1 && docker compose version >/dev/null 2>&1; then
  echo "==> 5/5 Validating Docker Compose dev, prod, observability, BYOAI, perf & scale configurations"
  docker compose -f compose.yaml -f compose.override.yaml config --quiet
  docker compose --env-file .env.example -f compose.yaml -f compose.prod.yaml config --quiet
  docker compose -f compose.yaml -f compose.observability.yaml config --quiet
  docker compose -f compose.yaml -f compose.ai.yaml config --quiet
  docker compose -f compose.yaml -f compose.perf.yaml config --quiet
  docker compose -f compose.yaml -f compose.scale.yaml config --quiet
else
  echo "==> 5/5 Skipping Docker Compose validation (docker compose not available)"
fi

echo "✅ All DocumentaWeb checks & Code Health Gate (>= 0.95) passed."
