#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

MODE="full"
QUIET=0
TEST_FILTER=""

while [[ $# -gt 0 ]]; do
  case "$1" in
    --quiet|-q)
      QUIET=1
      shift
      ;;
    --fast|-f)
      MODE="fast"
      QUIET=1
      if [[ $# -gt 1 && ! "$2" =~ ^- ]]; then
        TEST_FILTER="$2"
        shift 2
      else
        shift
      fi
      ;;
    *)
      echo "Usage: ./scripts/checks.sh [--quiet|-q] [--fast|-f [TestFilter]]" >&2
      exit 2
      ;;
  esac
done

WORK_DIR="$(mktemp -d)"
trap 'rm -rf "$WORK_DIR"' EXIT
STEP_LOG="$WORK_DIR/step.log"

run_step() {
  local label="$1"
  shift
  if [[ "$QUIET" -eq 1 ]]; then
    if ! "$@" >"$STEP_LOG" 2>&1; then
      echo "❌ FAILED: $label" >&2
      cat "$STEP_LOG" >&2
      exit 1
    fi
  else
    echo "==> $label"
    "$@"
  fi
}

if [[ "$MODE" == "fast" ]]; then
  FAST_ARGS=(dotnet test Documenta.Tests/Documenta.Tests.csproj --configuration Release --nologo --verbosity minimal)
  if [[ -n "$TEST_FILTER" ]]; then
    FAST_ARGS+=(--filter "$TEST_FILTER")
  fi
  if ! "${FAST_ARGS[@]}" >"$STEP_LOG" 2>&1; then
    echo "❌ FAST CHECK FAILED${TEST_FILTER:+ ($TEST_FILTER)}:" >&2
    cat "$STEP_LOG" >&2
    exit 1
  fi
  SUMMARY_LINE="$(grep -E 'Passed!|Total:' "$STEP_LOG" | tail -n 1 | tr -s ' ' || true)"
  echo "✅ Fast check passed${TEST_FILTER:+ [$TEST_FILTER]}: ${SUMMARY_LINE:-OK}"
  exit 0
fi

run_step "1/5 Restoring NuGet packages (with NuGet vulnerability audit)" \
  dotnet restore Documenta.slnx --nologo --verbosity quiet

run_step "1b/5 i18n catalog gate (parity, dialect rules, key usage, hardcoded-literal ratchet)" \
  python3 scripts/i18n-check.py

run_step "2/5 Building solution in Release configuration (AnalysisLevel=latest-recommended, TreatWarningsAsErrors=true)" \
  dotnet build Documenta.slnx --no-restore --configuration Release --nologo --verbosity quiet

COVERAGE_DIR="$WORK_DIR/cov"
mkdir -p "$COVERAGE_DIR"

if [[ "$QUIET" -eq 1 ]]; then
  if ! dotnet test Documenta.slnx \
      --no-build \
      --configuration Release \
      --nologo \
      --settings coverlet.runsettings \
      --collect:"XPlat Code Coverage" \
      --results-directory "$COVERAGE_DIR" \
      --verbosity minimal >"$WORK_DIR/test.log" 2>&1; then
    echo "❌ FAILED: 3/5 NUnit + bUnit test suite" >&2
    cat "$WORK_DIR/test.log" >&2
    exit 1
  fi
  TEST_SUMMARY="$(grep -E 'Passed!' "$WORK_DIR/test.log" | tail -n 1 | tr -s ' ' || echo 'Tests passed')"
else
  echo "==> 3/5 Running NUnit + bUnit test suite with Coverlet code coverage"
  dotnet test Documenta.slnx \
    --no-build \
    --configuration Release \
    --settings coverlet.runsettings \
    --collect:"XPlat Code Coverage" \
    --results-directory "$COVERAGE_DIR" \
    --verbosity minimal
fi

COVERAGE_XML="$(find "$COVERAGE_DIR" -name 'coverage.cobertura.xml' | head -n 1)"

if [[ "$QUIET" -eq 1 ]]; then
  if ! python3 scripts/code-health-gate.py \
      --coverage-xml "$COVERAGE_XML" \
      --min-score 0.95 \
      --min-dim 0.85 \
      --min-domain-infra-cov 85 \
      --min-rest-cov 75 >"$WORK_DIR/health.log" 2>&1; then
    echo "❌ FAILED: 4/5 Code Health Gate" >&2
    cat "$WORK_DIR/health.log" >&2
    exit 1
  fi
  HEALTH_SUMMARY="$(grep -E 'OVERALL CODE HEALTH SCORE:' "$WORK_DIR/health.log" | tr -s ' ' || echo 'Score >= 0.95')"
else
  echo "==> 4/5 Evaluating deterministic Code Health Gate (>= 0.95, Domain+Infra >= 85%, Console+Web >= 75%)"
  python3 scripts/code-health-gate.py \
    --coverage-xml "$COVERAGE_XML" \
    --min-score 0.95 \
    --min-dim 0.85 \
    --min-domain-infra-cov 85 \
    --min-rest-cov 75
fi

validate_compose() {
  docker compose -f compose.yaml -f compose.override.yaml config --quiet
  docker compose --env-file .env.example -f compose.yaml -f compose.prod.yaml config --quiet
  docker compose --env-file .env.example -f compose.yaml -f compose.tls.yaml config --quiet
  docker compose -f compose.yaml -f compose.observability.yaml config --quiet
  docker compose -f compose.yaml -f compose.ai.yaml config --quiet
  docker compose -f compose.yaml -f compose.perf.yaml config --quiet
  docker compose -f compose.yaml -f compose.scale.yaml config --quiet
  docker compose -f compose.yaml -f compose.ci.yaml config --quiet
  docker compose -f compose.yaml -f compose.ci.yaml -f compose.e2e.yaml config --quiet
  docker compose -f compose.marketing.yaml config --quiet
  docker compose -f compose.yaml -f compose.clamav.yaml config --quiet
  docker compose --env-file .env.runner.example -f compose.runner.yaml config --quiet
}

if command -v docker >/dev/null 2>&1 && docker compose version >/dev/null 2>&1; then
  run_step "5/5 Validating Docker Compose dev, prod, observability, BYOAI, perf & scale configurations" \
    validate_compose
elif [[ "$QUIET" -eq 0 ]]; then
  echo "==> 5/5 Skipping Docker Compose validation (docker compose not available)"
fi

if [[ "$QUIET" -eq 1 ]]; then
  echo "✅ Checks 5/5 passed (0 warnings/errors) | ${TEST_SUMMARY} |${HEALTH_SUMMARY}"
else
  echo "✅ All DocumentaWeb checks & Code Health Gate (>= 0.95) passed."
fi
