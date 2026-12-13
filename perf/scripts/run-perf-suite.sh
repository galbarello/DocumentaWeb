#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT_DIR"

COMPOSE_ARGS=(-f compose.yaml -f compose.perf.yaml)
RESULTS_DIR="$ROOT_DIR/perf/results"
SOAK_DURATION="120s"
STEP_DURATION_SEC="10"
UPDATE_BASELINE="false"
KEEP_UP="false"
LABEL="perf-run"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --long-soak)
      SOAK_DURATION="900s"
      shift
      ;;
    --quick)
      SOAK_DURATION="45s"
      STEP_DURATION_SEC="8"
      shift
      ;;
    --update-baseline)
      UPDATE_BASELINE="true"
      shift
      ;;
    --keep-up)
      KEEP_UP="true"
      shift
      ;;
    --label)
      LABEL="$2"
      shift 2
      ;;
    *)
      echo "Unknown option: $1" >&2
      exit 2
      ;;
  esac
done

cleanup() {
  if [[ "$KEEP_UP" != "true" ]]; then
    echo "==> Tearing down performance test Docker stack"
    docker compose "${COMPOSE_ARGS[@]}" --profile perf down -v --remove-orphans >/dev/null 2>&1 || true
  fi
}
trap cleanup EXIT

mkdir -p "$RESULTS_DIR"
rm -f "$RESULTS_DIR"/*.json "$RESULTS_DIR"/*.md

echo "==> 1/5 Starting clean production-bounded stack (web: 1 CPU/512MB, mongo: 1 CPU/1GB, minio: 1 CPU/512MB)"
docker compose "${COMPOSE_ARGS[@]}" --profile perf down -v --remove-orphans >/dev/null 2>&1 || true
docker compose "${COMPOSE_ARGS[@]}" up -d --build --wait

echo "==> 2/5 Waiting for /health/ready"
for _ in $(seq 1 30); do
  if curl -fsS http://127.0.0.1:8080/health/ready >/dev/null 2>&1; then
    break
  fi
  sleep 1
done
curl -fsS http://127.0.0.1:8080/health/ready >/dev/null

echo "==> 3/5 Seeding high-cardinality GatePass dataset"
python3 perf/scripts/seed-perf-data.py --base-url http://127.0.0.1:8080 --output "$RESULTS_DIR/fixture.json"

SCENARIOS=(
  "01-read-clearance-stress"
  "02-gate-scan-burst"
  "03-mixed-capacity-breakpoint"
  "04-auth-concurrency"
  "05-blazor-ssr-and-static"
  "06-soak-stability"
)

echo "==> 4/5 Running ${#SCENARIOS[@]} k6 stress & capacity scenarios with 1Hz resource telemetry"
for sc in "${SCENARIOS[@]}"; do
  echo "  -> Running ${sc} ..."
  python3 perf/scripts/capture-resources.py \
    --output "$RESULTS_DIR/${sc}.resources.json" &
  CAP_PID=$!

  set +e
  docker compose "${COMPOSE_ARGS[@]}" --profile perf run --rm \
    -e "SOAK_DURATION=${SOAK_DURATION}" \
    -e "STEP_DURATION_SEC=${STEP_DURATION_SEC}" \
    k6 run --summary-trend-stats="avg,min,med,max,p(90),p(95),p(99)" "/scripts/${sc}.js"
  K6_EXIT=$?
  set -e

  kill -TERM "$CAP_PID" >/dev/null 2>&1 || true
  wait "$CAP_PID" >/dev/null 2>&1 || true

  if [[ $K6_EXIT -ne 0 ]]; then
    echo "  [note] ${sc} exited with status ${K6_EXIT} (threshold breach recorded in summary JSON)"
  fi
  sleep 3
done

echo "==> 5/5 Aggregating capacity & resource metrics"
python3 perf/scripts/aggregate-results.py \
  --results-dir "$RESULTS_DIR" \
  --out-json "$RESULTS_DIR/run-summary.json" \
  --out-md "$RESULTS_DIR/run-report.md" \
  --label "$LABEL"

if [[ "$UPDATE_BASELINE" == "true" ]]; then
  cp "$RESULTS_DIR/run-summary.json" "$ROOT_DIR/perf/baseline.json"
  cp "$RESULTS_DIR/run-report.md" "$ROOT_DIR/perf/BASELINE_REPORT.md"
  echo "✅ Updated perf/baseline.json and perf/BASELINE_REPORT.md"
elif [[ -f "$ROOT_DIR/perf/baseline.json" ]]; then
  python3 scripts/perf-gate.py --baseline perf/baseline.json --current "$RESULTS_DIR/run-summary.json" --mode regression
fi
