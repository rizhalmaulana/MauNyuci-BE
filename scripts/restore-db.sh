#!/usr/bin/env bash
set -euo pipefail

# ==============================================================================
# MauNyuci PostgreSQL Restore Script
# Penggunaan:
#   ./scripts/restore-db.sh /path/to/mau_nyuci_db_20261129_020000.sql.gz
# ==============================================================================

if [[ $# -lt 1 ]]; then
  echo "Penggunaan: $0 <path-ke-file-backup.sql.gz>"
  exit 1
fi

BACKUP_FILE="$1"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT_DIR="$(dirname "$SCRIPT_DIR")"
ENV_FILE="$PROJECT_DIR/.env"

if [[ ! -f "$BACKUP_FILE" ]]; then
  echo "[ERROR] File backup tidak ditemukan: $BACKUP_FILE"
  exit 1
fi

if [[ ! -f "$ENV_FILE" ]]; then
  echo "[ERROR] File .env tidak ditemukan di $ENV_FILE"
  exit 1
fi

set -a
# shellcheck disable=SC1090
source "$ENV_FILE"
set +a

DB_CONTAINER="${DB_CONTAINER:-maunyuci_db}"
DB_USER="${DB_USER:-maunyuci_admin}"
DB_NAME="${DB_NAME:-mau_nyuci_db}"

echo "PERINGATAN: Proses ini akan menimpa seluruh data di database '$DB_NAME'!"
read -r -p "Ketik 'RESTORE' untuk melanjutkan: " CONFIRM
if [[ "$CONFIRM" != "RESTORE" ]]; then
  echo "Restore dibatalkan."
  exit 0
fi

echo "[INFO] Menghentikan sementara container API agar tidak ada koneksi aktif..."
docker stop maunyuci_api >/dev/null 2>&1 || true

echo "[INFO] Membuat ulang skema public dan memulihkan dari $BACKUP_FILE..."
docker exec "$DB_CONTAINER" psql -U "$DB_USER" -d "$DB_NAME" -v ON_ERROR_STOP=1 -c "DROP SCHEMA public CASCADE; CREATE SCHEMA public; CREATE EXTENSION IF NOT EXISTS postgis;"
gunzip -c "$BACKUP_FILE" | docker exec -i "$DB_CONTAINER" psql -U "$DB_USER" -d "$DB_NAME" -v ON_ERROR_STOP=1

echo "[INFO] Menyalakan kembali container API..."
docker start maunyuci_api >/dev/null 2>&1 || true

echo "[OK] Restore database '$DB_NAME' berhasil diselesaikan!"
