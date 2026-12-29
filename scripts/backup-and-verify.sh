#!/usr/bin/env bash
# DocumentaWeb — Automated MongoDB 8.0 + MinIO Backup & Ephemeral Restore Verification
# Usage:
#   ./scripts/backup-and-verify.sh [--mongo-container <name>] [--minio-container <name>] [--out-dir backups] [--keep 7] [--verify-restore]
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
OUT_DIR="$ROOT_DIR/backups"
MONGO_CONTAINER=""
MINIO_CONTAINER=""
MONGO_USER="${MONGO_ROOT_USER:-documenta}"
MONGO_PASS="${MONGO_ROOT_PASSWORD:-dev-only-password}"
MONGO_DB="${MONGO_DB_NAME:-documenta}"
KEEP=7
VERIFY_RESTORE=0

while [[ $# -gt 0 ]]; do
  case "$1" in
    --mongo-container) MONGO_CONTAINER="$2"; shift 2 ;;
    --minio-container) MINIO_CONTAINER="$2"; shift 2 ;;
    --out-dir) OUT_DIR="$2"; shift 2 ;;
    --keep) KEEP="$2"; shift 2 ;;
    --verify-restore) VERIFY_RESTORE=1; shift ;;
    -h|--help)
      echo "Usage: $0 [--mongo-container <name>] [--minio-container <name>] [--out-dir backups] [--keep 7] [--verify-restore]"
      exit 0
      ;;
    *) echo "Unknown arg: $1" >&2; exit 2 ;;
  esac
done

if [[ -z "$MONGO_CONTAINER" ]]; then
  MONGO_CONTAINER="$(docker ps --format '{{.Names}}' | grep -E 'mongo' | head -n 1 || true)"
fi
if [[ -z "$MONGO_CONTAINER" ]]; then
  echo "No running MongoDB container found. Pass --mongo-container <name>." >&2
  exit 1
fi

STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
DEST="$OUT_DIR/$STAMP"
mkdir -p "$DEST"

echo "=== [Backup] Dumping MongoDB '$MONGO_DB' from $MONGO_CONTAINER ==="
docker exec "$MONGO_CONTAINER" mongodump \
  --username "$MONGO_USER" \
  --password "$MONGO_PASS" \
  --authenticationDatabase admin \
  --db "$MONGO_DB" \
  --archive --gzip > "$DEST/mongo-${MONGO_DB}.archive.gz"

if [[ -z "$MINIO_CONTAINER" ]]; then
  MINIO_CONTAINER="$(docker ps --format '{{.Names}}' | grep -E 'minio' | head -n 1 || true)"
fi
if [[ -n "$MINIO_CONTAINER" && "$MINIO_CONTAINER" != "none" ]]; then
  echo "=== [Backup] Archiving MinIO /data from $MINIO_CONTAINER ==="
  docker cp "$MINIO_CONTAINER:/data" "$DEST/minio-data"
  tar -czf "$DEST/minio-data.tar.gz" -C "$DEST/minio-data" .
  rm -rf "$DEST/minio-data"
fi

(
  cd "$DEST"
  shasum -a 256 * > SHA256SUMS
)
echo "✅ Backup written & checksummed at $DEST"

if [[ "$VERIFY_RESTORE" -eq 1 ]]; then
  VERIFY_NAME="documenta-restore-verify-$$"
  cleanup_verify() {
    docker rm -f "$VERIFY_NAME" >/dev/null 2>&1 || true
  }
  trap cleanup_verify EXIT

  echo "=== [Verify] Starting ephemeral mongo:8.0 container ($VERIFY_NAME) ==="
  docker run -d --name "$VERIFY_NAME" \
    -e MONGO_INITDB_ROOT_USERNAME="$MONGO_USER" \
    -e MONGO_INITDB_ROOT_PASSWORD="$MONGO_PASS" \
    mongo:8.0 >/dev/null

  for _ in $(seq 1 30); do
    if docker exec "$VERIFY_NAME" mongosh --quiet --eval "db.runCommand({ ping: 1 }).ok" >/dev/null 2>&1; then
      break
    fi
    sleep 1
  done

  docker exec -i "$VERIFY_NAME" mongorestore \
    --username "$MONGO_USER" \
    --password "$MONGO_PASS" \
    --authenticationDatabase admin \
    --archive --gzip --drop < "$DEST/mongo-${MONGO_DB}.archive.gz" >/dev/null

  LIVE_COLS="$(docker exec "$MONGO_CONTAINER" mongosh --quiet -u "$MONGO_USER" -p "$MONGO_PASS" --authenticationDatabase admin "$MONGO_DB" --eval "db.getCollectionNames().length")"
  RESTORED_COLS="$(docker exec "$VERIFY_NAME" mongosh --quiet -u "$MONGO_USER" -p "$MONGO_PASS" --authenticationDatabase admin "$MONGO_DB" --eval "db.getCollectionNames().length")"
  echo "=== [Verify] Collections: live=$LIVE_COLS, restored=$RESTORED_COLS ==="
  if [[ "$RESTORED_COLS" -lt "$LIVE_COLS" ]]; then
    echo "❌ Restore verification failed: restored collection count ($RESTORED_COLS) < live ($LIVE_COLS)" >&2
    exit 1
  fi
  echo "✅ Restore verification drill PASSED."
fi

if [[ "$KEEP" -gt 0 ]] && [[ -d "$OUT_DIR" ]]; then
  ls -1dt "$OUT_DIR"/*/ 2>/dev/null | tail -n +"$((KEEP + 1))" | xargs -r rm -rf || true
fi
