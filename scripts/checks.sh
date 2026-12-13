#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

echo "==> 1/4 Restoring NuGet packages (with NuGet vulnerability audit)"
dotnet restore Documenta.slnx

echo "==> 2/4 Building solution in Release configuration (TreatWarningsAsErrors=true)"
dotnet build Documenta.slnx --no-restore --configuration Release

echo "==> 3/4 Running NUnit + bUnit test suite"
dotnet test Documenta.slnx --no-build --configuration Release --verbosity normal

if command -v docker >/dev/null 2>&1 && docker compose version >/dev/null 2>&1; then
  echo "==> 4/4 Validating Docker Compose dev, prod, observability & BYOAI configurations"
  docker compose -f compose.yaml -f compose.override.yaml config --quiet
  docker compose --env-file .env.example -f compose.yaml -f compose.prod.yaml config --quiet
  docker compose -f compose.yaml -f compose.observability.yaml config --quiet
  docker compose -f compose.yaml -f compose.ai.yaml config --quiet
else
  echo "==> 4/4 Skipping Docker Compose validation (docker compose not available)"
fi

echo "✅ All DocumentaWeb checks passed."
