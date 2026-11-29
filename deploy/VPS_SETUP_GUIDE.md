# Panduan Setup VPS Multi-Service (`beyond-service`)

Panduan ringkas untuk menyiapkan VPS **Ubuntu Server 24.04 LTS** (2 vCPU, 4 GB RAM, 60 GB Storage) dengan arsitektur **Shared Caddy Gateway + Isolated Stacks** untuk menjalankan **MauNyuci API** dan **Beyond Office**.

---

## 1. Hardening Awal Host VPS (Jalankan 1x)

```bash
# 1. Update sistem & install Docker Engine + Compose v2
apt update && apt upgrade -y
curl -fsSL https://get.docker.com | sh

# 2. Pasang 2 GB Swap (pengaman saat docker build)
fallocate -l 2G /swapfile
chmod 600 /swapfile
mkswap /swapfile
swapon /swapfile
echo '/swapfile none swap sw 0 0' >> /etc/fstab

# 3. Konfigurasi rotasi log Docker secara global (mencegah disk 60 GB penuh)
cat <<'EOF' > /etc/docker/daemon.json
{
  "log-driver": "json-file",
  "log-opts": {
    "max-size": "10m",
    "max-file": "3"
  }
}
EOF
systemctl restart docker

# 4. Firewall UFW (hanya buka SSH, HTTP, HTTPS)
ufw allow OpenSSH
ufw allow 80/tcp
ufw allow 443/tcp
ufw allow 443/udp
ufw --force enable
```

---

## 2. Setup Shared Caddy Gateway (`/srv/proxy`)

```bash
mkdir -p /srv/proxy /srv/maunyuci /srv/beyond-office

# Clone MauNyuci terlebih dahulu lalu salin template shared-proxy
git clone https://github.com/rizhalmaulana/MauNyuci-BE.git /srv/maunyuci
cp /srv/maunyuci/deploy/shared-proxy/* /srv/proxy/
cp /srv/proxy/.env.example /srv/proxy/.env
chmod +x /srv/proxy/reload-caddy.sh

# Jalankan Shared Caddy (otomatis membuat network bersama bts_proxy_net)
cd /srv/proxy
docker compose up -d
```

> **Catatan Zero-Downtime**: Setiap kali mengubah `/srv/proxy/Caddyfile`, selalu jalankan `/srv/proxy/reload-caddy.sh` (memvalidasi sintaks sebelum reload tanpa memutus koneksi aktif).

---

## 3. Deploy Stack MauNyuci (`/srv/maunyuci`)

1. Pastikan DNS A-Record `api.beyondtalentservice.id` sudah diarahkan ke IP VPS `beyond-service`.
2. Siapkan file rahasia di `/srv/maunyuci`:
   - Buat `/srv/maunyuci/.env` dari `.env.example` (isi `DB_PASSWORD`, `JWT_KEY` baru >= 32 karakter, `HANGFIRE_USER/PASSWORD` jika dibutuhkan, dan `R2_BACKUP_*`).
   - Upload via SCP dari mesin lokal:
     - `MauNyuci.Api/appsettings.Production.json`
     - `MauNyuci.Api/firebase-service-account.json`
3. Jalankan stack:
   ```bash
   cd /srv/maunyuci
   chmod +x scripts/backup-db.sh scripts/restore-db.sh
   docker compose up -d --build
   ```
4. Verifikasi:
   ```bash
   curl -i https://api.beyondtalentservice.id/health
   ```

---

## 4. Aktifkan Automated Off-Site Backup Harian (Cron)

Jalankan `crontab -e` lalu tambahkan:
```cron
# Backup harian MauNyuci DB jam 02:00 WIB -> Lokal (7 hari) + Cloudflare R2
0 2 * * * /srv/maunyuci/scripts/backup-db.sh >> /var/log/maunyuci-backup.log 2>&1

# Bersihkan dangling Docker images seminggu sekali (Minggu jam 04:00)
0 4 * * 0 docker image prune -f >> /var/log/docker-prune.log 2>&1
```

---

## 5. Kontrak Integrasi Service Lain (Beyond Office)

| Parameter | Nilai Kontrak |
| --- | --- |
| External Shared Network | `bts_proxy_net` |
| Upstream Alias MauNyuci | `maunyuci_api:8080` |
| Upstream Alias Beyond Office | `beyond_office_app:80` |
| Isolasi Database | DB **wajib** hanya di internal network masing-masing, tidak boleh masuk `bts_proxy_net` |
| Alokasi Budget RAM (Total 4 GB) | Proxy `128m` + MauNyuci (`768m` DB + `768m` API) + Beyond Office (`512m` DB + `768m` App) |
