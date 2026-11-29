#!/usr/bin/env bash
set -euo pipefail

# ==============================================================================
# MauNyuci Automated PostgreSQL Backup -> Local (7 hari) + Cloudflare R2 Off-Site
# Jadwalkan di VPS via crontab -e (contoh setiap hari jam 02:00 WIB):
#   0 2 * * * /path/to/MauNyuci/scripts/backup-db.sh >> /var/log/maunyuci-backup.log 2>&1
# ==============================================================================

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT_DIR="$(dirname "$SCRIPT_DIR")"
ENV_FILE="$PROJECT_DIR/.env"
BACKUP_DIR="$PROJECT_DIR/backups"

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
BACKUP_RETENTION_DAYS="${BACKUP_RETENTION_DAYS:-7}"

TIMESTAMP="$(date -u +"%Y%m%d_%H%M%S")"
YEAR_MONTH="$(date -u +"%Y/%m")"
FILENAME="${DB_NAME}_${TIMESTAMP}.sql.gz"
LOCAL_PATH="$BACKUP_DIR/$FILENAME"

mkdir -p "$BACKUP_DIR"

echo "[$(date -u +"%Y-%m-%dT%H:%M:%SZ")] Memulai backup database '$DB_NAME' dari container '$DB_CONTAINER'..."

docker exec "$DB_CONTAINER" pg_dump -U "$DB_USER" -d "$DB_NAME" --no-owner --no-acl | gzip -9 > "$LOCAL_PATH"

if [[ ! -s "$LOCAL_PATH" ]]; then
  echo "[ERROR] File backup kosong atau gagal dibuat: $LOCAL_PATH"
  rm -f "$LOCAL_PATH"
  exit 1
fi

FILESIZE="$(du -h "$LOCAL_PATH" | cut -f1)"
echo "[OK] Backup lokal berhasil: $LOCAL_PATH ($FILESIZE)"

# Upload ke Cloudflare R2 jika kredensial backup dikonfigurasi
if [[ -n "${R2_BACKUP_ENDPOINT:-}" && -n "${R2_BACKUP_BUCKET:-}" && -n "${R2_BACKUP_ACCESS_KEY:-}" && -n "${R2_BACKUP_SECRET_KEY:-}" ]]; then
  R2_KEY="db-backups/${YEAR_MONTH}/${FILENAME}"
  echo "[INFO] Mengunggah backup ke Cloudflare R2: s3://${R2_BACKUP_BUCKET}/${R2_KEY}..."

  docker run --rm \
    -e AWS_ACCESS_KEY_ID="$R2_BACKUP_ACCESS_KEY" \
    -e AWS_SECRET_ACCESS_KEY="$R2_BACKUP_SECRET_KEY" \
    -e AWS_DEFAULT_REGION="auto" \
    -v "$BACKUP_DIR:/backups:ro" \
    amazon/aws-cli:latest \
    s3 cp "/backups/${FILENAME}" "s3://${R2_BACKUP_BUCKET}/${R2_KEY}" \
    --endpoint-url "$R2_BACKUP_ENDPOINT" \
    --only-show-errors

  echo "[OK] Backup off-site berhasil diunggah ke Cloudflare R2."
else
  echo "[WARN] Variabel R2_BACKUP_* belum lengkap di .env. Backup hanya tersimpan di disk lokal VPS."
fi

# Hapus backup lokal yang lebih tua dari BACKUP_RETENTION_DAYS
find "$BACKUP_DIR" -type f -name "${DB_NAME}_*.sql.gz" -mtime +"$BACKUP_RETENTION_DAYS" -delete
echo "[OK] Pembersihan backup lokal (retensi ${BACKUP_RETENTION_DAYS} hari) selesai."
