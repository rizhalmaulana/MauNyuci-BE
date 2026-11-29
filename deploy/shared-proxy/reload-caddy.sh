#!/usr/bin/env bash
set -euo pipefail

# ==============================================================================
# Safe Zero-Downtime Caddy Reload Script (Mitigasi SPOF Proxy)
# Selalu memvalidasi sintaks Caddyfile sebelum menerapkan perubahan.
# ==============================================================================

echo "[1/2] Memvalidasi sintaks /etc/caddy/Caddyfile..."
docker exec bts_caddy caddy validate --config /etc/caddy/Caddyfile

echo "[2/2] Melakukan zero-downtime reload Caddy..."
docker exec bts_caddy caddy reload --config /etc/caddy/Caddyfile --force

echo "[OK] Caddy berhasil di-reload tanpa downtime!"
