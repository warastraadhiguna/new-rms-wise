# Deploy HQ ke server Ubuntu 22.04

Panduan ini memasang web HQ (Laravel, `src/hq`) di server Ubuntu 22.04 yang sudah berjalan, dari nol
sampai login pertama. Semua file konfigurasi ada di `deploy/hq/`.

| Komponen | Nilai |
|---|---|
| Domain | `7bintang-mart.wan-client.com` |
| Web server | Nginx 1.18 (sudah terpasang) |
| PHP | PHP 8.4-FPM (sudah terpasang). Aplikasi ini memakai pool sendiri. |
| Database | MySQL 8.4 di `127.0.0.1:3307`, layanan `mysql84.service`, klien di `/opt/mysql84/bin` (sudah terpasang). Database `pos_hq`. |
| Jangan dipakai | `mysql.service`, `mysql` dan `mysqldump` di PATH: itu MariaDB 10.6 milik aplikasi lain |
| Folder aplikasi | `/var/www/pos-hq`: checkout seluruh repo (`src/hq` + `database/migrations`) |
| User Linux | `poshq`: pemilik kode, proses PHP, worker, dan backup |
| Socket PHP-FPM | `/run/php/pos-hq-fpm.sock` |
| Backup | `/var/backups/pos-hq`, harian pukul 01:30 WIB, disimpan 14 hari |
| Log | `/var/www/pos-hq/src/hq/storage/logs`, `/var/log/pos-hq`, `/var/log/nginx/pos-hq.*` |

## Prinsip: aplikasi lain tidak boleh terganggu

Server ini juga menjalankan aplikasi lain. Karena itu, panduan ini **hanya menambah** hal-hal berikut:

- satu user Linux;
- satu site Nginx;
- satu pool PHP-FPM;
- satu database dan dua user MySQL;
- empat unit systemd.

Panduan ini **tidak mengubah**:

- `nginx.conf`;
- `php.ini`;
- pool `www`;
- konfigurasi MySQL 8.4 maupun MariaDB;
- site aplikasi lain.

Aturan yang dipakai sepanjang panduan:

- **Reload, bukan restart.** Nginx dan PHP-FPM hanya di-*reload* (`systemctl reload`): proses lama menyelesaikan request yang sedang berjalan, jadi tidak ada koneksi yang putus. Jangan memakai `restart` untuk keduanya.
- **Selalu uji sebelum reload.** Jalankan `nginx -t` dan `php-fpm8.4 -t` lebih dulu. Kalau hasilnya gagal, jangan reload: hapus file yang baru disalin, lalu periksa lagi.
- **Node.js hanya untuk user `poshq`.** Node.js dipasang lewat nvm di home `poshq`, jadi Node.js sistem (kalau ada aplikasi lain yang memakainya) tidak berubah.

Semua perintah di bawah dijalankan sebagai user dengan sudo, kecuali yang ditulis `sudo -u poshq`.

## 1. Pemeriksaan awal (hanya membaca, tidak mengubah apa pun)

```bash
lsb_release -d                       # Ubuntu 22.04
nginx -v                             # nginx/1.18.x
php8.4 -v                            # PHP 8.4.x
php8.4 -m | grep -iE '^(pdo_mysql|mysqlnd|mbstring|xml|dom|curl|zip|bcmath|intl|gd|fileinfo|tokenizer|ctype|openssl)$'
systemctl status mysql84 --no-pager | head -3      # MySQL 8.4: active (running)
/opt/mysql84/bin/mysql --version     # Ver 8.4.x (klien MySQL 8.4; `mysql` di PATH adalah MariaDB)
/opt/mysql84/bin/mysql --no-defaults -h 127.0.0.1 -P 3307 -u root -p -e "SELECT VERSION()"   # 8.4.x, bukan ...-MariaDB
ss -ltnp | grep -E ':(80|443|3307)\b' # Nginx di 80/443, MySQL di 3307
df -h /var                           # sisa ruang disk minimal beberapa GB (kode + node_modules + backup)
dig +short 7bintang-mart.wan-client.com   # harus mengarah ke IP publik server ini
grep -rn "7bintang-mart" /etc/nginx/sites-enabled/ || echo "domain belum dipakai site lain"
certbot --version && certbot plugins  # cari "nginx" di daftar plugin
git --version; composer --version || echo "composer belum ada"
```

Ekstensi PHP yang dibutuhkan:

- pdo_mysql
- mbstring
- xml / dom
- curl
- zip (paket RMS 2)
- bcmath
- intl
- gd (PDF)
- fileinfo
- tokenizer
- ctype
- openssl

Kalau ada ekstensi yang belum terpasang:

```bash
sudo apt install php8.4-mysql php8.4-mbstring php8.4-xml php8.4-curl php8.4-zip php8.4-bcmath php8.4-intl php8.4-gd
sudo php-fpm8.4 -t && sudo systemctl reload php8.4-fpm
```

Ekstensi baru juga aktif untuk aplikasi lain. Ini aman: ekstensi hanya menambah fungsi dan tidak mengubah perilaku yang sudah ada.

Kalau Composer belum ada, pasang di `/usr/local/bin/composer`. Ikuti petunjuk resmi di <https://getcomposer.org/download/> dan cocokkan checksum installer-nya.

Kalau certbot belum ada: `sudo apt install certbot python3-certbot-nginx`.

## 2. User Linux dan folder

```bash
sudo adduser --disabled-password --gecos "POS HQ" poshq
sudo install -d -o poshq -g poshq -m 755 /var/www/pos-hq
sudo install -d -o poshq -g poshq -m 750 /var/log/pos-hq /var/backups/pos-hq
sudo install -d -o root  -g poshq -m 750 /etc/pos-hq
sudo install -d -o root  -g root  -m 755 /var/www/letsencrypt
```

User `poshq` tidak punya password, jadi tidak bisa login dengan password. User ini dipakai lewat `sudo -u poshq`.

Nginx (`www-data`) cukup bisa *membaca* `public/`. Proses PHP berjalan sebagai `poshq`.

## 3. Database MySQL

Server ini menjalankan dua database: MySQL 8.4 (untuk HQ) dan MariaDB 10.6 (aplikasi lain). Semua perintah
database di panduan ini memakai klien MySQL 8.4 dengan path lengkap, `/opt/mysql84/bin/mysql` dan
`/opt/mysql84/bin/mysqldump`, selalu dengan `-h 127.0.0.1 -P 3307`:

- **Jangan memakai `mysql` atau `mysqldump` tanpa path.** Itu klien MariaDB, dan tanpa `-P 3307` perintahnya masuk ke MariaDB.
- **`--no-defaults` (harus opsi pertama).** Klien MySQL 8.4 tidak membaca `/etc/mysql/my.cnf` milik MariaDB, yang bisa berisi opsi yang tidak dikenal MySQL atau mengarah ke socket MariaDB.
- **`-h 127.0.0.1`, bukan `localhost`.** Koneksi selalu lewat TCP ke port 3307, bukan lewat socket.

Masuk sebagai admin MySQL 8.4 (password ditanyakan, tidak ditulis di command line):

```bash
/opt/mysql84/bin/mysql --no-defaults -h 127.0.0.1 -P 3307 -u root -p
```

Pastikan `SELECT VERSION();` menampilkan `8.4.x`, lalu jalankan SQL di bawah. Ganti kedua password dengan password acak yang panjang, misalnya hasil `openssl rand -base64 24`.

```sql
CREATE DATABASE pos_hq CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;

-- Aplikasi: hanya database pos_hq (migrasi butuh CREATE/ALTER/INDEX/REFERENCES).
CREATE USER 'pos_hq'@'127.0.0.1' IDENTIFIED BY 'GANTI-password-aplikasi';
CREATE USER 'pos_hq'@'localhost' IDENTIFIED BY 'GANTI-password-aplikasi';
GRANT ALL PRIVILEGES ON pos_hq.* TO 'pos_hq'@'127.0.0.1', 'pos_hq'@'localhost';

-- Backup: hanya membaca.
CREATE USER 'pos_backup'@'127.0.0.1' IDENTIFIED BY 'GANTI-password-backup';
CREATE USER 'pos_backup'@'localhost' IDENTIFIED BY 'GANTI-password-backup';
GRANT SELECT, SHOW VIEW, TRIGGER, LOCK TABLES ON pos_hq.* TO 'pos_backup'@'127.0.0.1', 'pos_backup'@'localhost';

SELECT @@default_storage_engine;   -- harus InnoDB
```

Catatan:

- **Tabel non-InnoDB.** Aplikasi menolak berjalan kalau ada tabel yang bukan InnoDB. Semua migrasi sudah menulis `ENGINE=InnoDB`.
- **Tidak ada hak global.** User `pos_hq` dan `pos_backup` tidak bisa melihat database aplikasi lain.

Simpan kredensial backup dalam file `.cnf` khusus, bukan di command line, supaya tidak muncul di daftar proses atau history shell. File ini milik `poshq` dengan izin 600:

```bash
sudo install -o poshq -g poshq -m 600 /dev/null /etc/pos-hq/backup.cnf
sudo nano /etc/pos-hq/backup.cnf
```

Isinya:

```ini
[client]
user=pos_backup
password=GANTI-password-backup
host=127.0.0.1
port=3307
```

Periksa izin dan koneksinya:

```bash
stat -c '%U %a' /etc/pos-hq/backup.cnf      # poshq 600
sudo -u poshq /opt/mysql84/bin/mysql --defaults-file=/etc/pos-hq/backup.cnf -h 127.0.0.1 -P 3307 -e "SELECT VERSION(), CURRENT_USER()"
```

`backup-mysql.sh` menolak berjalan dalam tiga keadaan:

- file `.cnf` bukan milik `poshq` dengan izin 600;
- `/opt/mysql84/bin/mysqldump` bukan versi 8.4;
- server yang tersambung bukan MySQL 8.4.x (misalnya MariaDB).

## 4. Kode dari GitHub

Repo bersifat privat. Buat *deploy key* (hanya baca) untuk user `poshq`:

```bash
sudo -u poshq -H ssh-keygen -t ed25519 -N "" -C "pos-hq@7bintang-mart" -f /home/poshq/.ssh/id_ed25519
sudo cat /home/poshq/.ssh/id_ed25519.pub
```

1. Di GitHub, buka repo → Settings → Deploy keys → Add deploy key.
2. Tempel public key tadi. **Jangan** centang "Allow write access".
3. Clone repo ke folder aplikasi:

```bash
sudo -u poshq -H git clone git@github.com:warastraadhiguna/new-rms-wise.git /var/www/pos-hq
```

Kalau ditanya fingerprint host GitHub, cocokkan dengan <https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/githubs-ssh-key-fingerprints>.

## 5. Node.js 22 (hanya untuk user poshq)

Node.js dipakai untuk build front-end saat deploy. Pasang lewat nvm di home `poshq`:

```bash
sudo -u poshq -H bash -c 'curl -fsSL https://raw.githubusercontent.com/nvm-sh/nvm/v0.40.3/install.sh | bash'
sudo -u poshq -H bash -c 'source ~/.nvm/nvm.sh && nvm install 22 && nvm alias default 22 && node -v'
```

`deploy.sh` memuat nvm ini sendiri.

## 6. File `.env`

```bash
cd /var/www/pos-hq/src/hq
sudo -u poshq cp ../../deploy/hq/.env.production.example .env
sudo -u poshq chmod 640 .env
sudo -u poshq sed -i "s|^APP_KEY=.*|APP_KEY=base64:$(openssl rand -base64 32)|" .env
sudo -u poshq nano .env
```

Di editor, isi `DB_PASSWORD` dengan password aplikasi dari langkah 3. Biarkan nilai lain seperti di contoh. Nilai pentingnya:

- `APP_ENV=production`
- `APP_DEBUG=false`
- `DB_PORT=3307`
- `QUEUE_CONNECTION=database`
- session dan cache di database
- `SESSION_SECURE_COOKIE=true`

Jaga `APP_KEY`:

- **Simpan salinannya di tempat aman** (password manager). `APP_KEY` dibutuhkan untuk memulihkan server dari backup.
- **Jangan menggantinya** setelah aplikasi berjalan: session dan data terenkripsi menjadi tidak terbaca.

## 7. Pool PHP-FPM sendiri

```bash
sudo cp /var/www/pos-hq/deploy/hq/php-fpm/pos-hq.conf /etc/php/8.4/fpm/pool.d/pos-hq.conf
sudo php-fpm8.4 -t && sudo systemctl reload php8.4-fpm
ls -l /run/php/pos-hq-fpm.sock         # srw-rw---- www-data www-data
```

Pool ini:

- berjalan sebagai `poshq`;
- memakai `pm = ondemand`: tidak ada proses menganggur yang memakan memori aplikasi lain;
- memakai batas upload 64M untuk paket RMS 2 (aplikasi menerima paket sampai 50 MB);
- memberi batas waktu 300 detik untuk dry run atau impor RMS 2.

Kalau `php-fpm8.4 -t` gagal: hapus `/etc/php/8.4/fpm/pool.d/pos-hq.conf`, jangan reload, lalu periksa pesan kesalahannya.

## 8. Deploy pertama

Pasang rilis pertama, tag `v1.0.0`. Selalu deploy tag rilis, bukan branch: tag tidak berubah, jadi yang terpasang di server jelas versinya.

```bash
sudo -u poshq -H /var/www/pos-hq/deploy/hq/deploy.sh v1.0.0
```

Skrip ini menjalankan:

1. `git fetch`, lalu checkout tag/branch yang diminta;
2. `composer install --no-dev --optimize-autoloader`;
3. `npm ci` dan `npm run build`;
4. `pos:migrate` (skema dari `database/migrations`) dan `migrate --force`;
5. `pos:setup` (data sistem);
6. cache config, route, view, dan event;
7. `queue:restart`.

Pada deploy pertama, belum ada versi lama, jadi tidak ada mode maintenance. Hasil akhirnya harus `==> deployed v1.0.0 (...)`.

Kalau ada langkah yang gagal, skrip berhenti dan menampilkan baris yang gagal. Perbaiki penyebabnya lalu jalankan lagi. Skrip ini aman diulang.

## 9. Sertifikat HTTPS (certbot)

Site Nginx menunjuk ke file sertifikat, jadi sertifikat harus ada lebih dulu. Ambil dengan plugin nginx dalam mode `certonly`:

```bash
sudo certbot certonly --nginx -d 7bintang-mart.wan-client.com
```

Mode `certonly` hanya mengambil sertifikat, tidak mengubah file konfigurasi Nginx. Perpanjangan otomatis berjalan lewat `certbot.timer`, yang sudah terpasang bersama certbot. Uji perpanjangan dengan `sudo certbot renew --dry-run`.

Kalau plugin nginx tidak tersedia, pakai webroot:

1. Buat site sementara yang hanya berisi blok `server { listen 80; ... }` dari `deploy/hq/nginx/pos-hq.conf` (bagian HTTP saja).
2. Jalankan `nginx -t`, lalu reload.
3. Ambil sertifikat: `sudo certbot certonly --webroot -w /var/www/letsencrypt -d 7bintang-mart.wan-client.com`.
4. Pasang site lengkap di langkah 10.

## 10. Site Nginx

```bash
sudo cp /var/www/pos-hq/deploy/hq/nginx/pos-hq.conf /etc/nginx/sites-available/pos-hq.conf
sudo ln -s /etc/nginx/sites-available/pos-hq.conf /etc/nginx/sites-enabled/pos-hq.conf
sudo nginx -t && sudo systemctl reload nginx
```

Kalau `nginx -t` gagal: `sudo rm /etc/nginx/sites-enabled/pos-hq.conf`, jangan reload. Site lain tetap berjalan seperti sebelumnya.

Site ini mengatur:

- redirect HTTP → HTTPS;
- HTTP/2;
- TLS 1.2 dan 1.3;
- header keamanan: HSTS (tanpa `includeSubDomains`, karena subdomain lain milik pihak lain), `X-Frame-Options`, `nosniff`, `Referrer-Policy`, `Permissions-Policy`, dan CSP `frame-ancestors`;
- gzip;
- `client_max_body_size 64m`;
- cache panjang untuk `/build/`;
- PHP hanya lewat `index.php`;
- file berawalan titik (`.env`, `.git`) tidak pernah dikirim.

## 11. Worker antrean, scheduler, backup harian

```bash
sudo cp /var/www/pos-hq/deploy/hq/systemd/pos-hq-*.service /var/www/pos-hq/deploy/hq/systemd/pos-hq-*.timer /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now pos-hq-queue.service pos-hq-scheduler.service pos-hq-backup.timer
systemctl status pos-hq-queue pos-hq-scheduler --no-pager
systemctl list-timers pos-hq-backup.timer --no-pager
```

| Unit | Isi |
|---|---|
| `pos-hq-queue` | `queue:work database`. Restart otomatis; deploy memakai `queue:restart` supaya worker pindah ke kode baru. |
| `pos-hq-scheduler` | `schedule:work`. Menjalankan `pos:stock-integrity` setiap pukul 02:00 WIB. Restart otomatis. |
| `pos-hq-backup.timer` | Menjalankan `deploy/hq/backup-mysql.sh` (klien `/opt/mysql84/bin/mysqldump`) setiap pukul 01:30 WIB. Kalau server mati pada jam itu, backup berjalan saat server menyala lagi. |

Ketiga unit menunggu `mysql84.service` (MySQL 8.4), bukan `mysql.service` (MariaDB di server ini).

## 12. User OWNER yang sebenarnya

`pos:setup` sudah berjalan di `deploy.sh`: data sistem dibuat, tetapi belum ada OWNER. Buat OWNER pertama secara interaktif:

```bash
sudo -u poshq -H bash -c 'cd /var/www/pos-hq/src/hq && php8.4 artisan pos:setup'
```

Perintah ini menanyakan username dan password. Password diketik tanpa tampil di layar.

Ketentuan OWNER:

- **Username:** nama pemilik yang sebenarnya, misalnya `budi.santoso`, bukan `admin`. Hanya huruf kecil, angka, `.`, `_`, `-`.
- **Password:** minimal 12 karakter, unik, dan disimpan di password manager. Aplikasi menolak password di bawah 8 karakter.
- **Jangan isi lewat opsi.** Jangan memakai `--owner-password=...` di command line, karena password akan tersimpan di history shell dan terlihat di daftar proses.
- **Jangan jalankan `pos:seed-dev`** di server. Perintah itu membuat `admin` / `admin123` dan data contoh. Database `pos_hq` toh akan ditolaknya.

`pos:setup` hanya membuat OWNER kalau belum ada OWNER aktif. Menjalankannya lagi tidak mengubah apa pun.

Setelah login, OWNER membuat user lain (HQ_ADMIN dan seterusnya) dari menu pengguna, masing-masing dengan password sendiri.

## 13. Uji setelah deploy

Uji dari laptop (di luar server):

```bash
curl -sI http://7bintang-mart.wan-client.com/      | head -3   # 301 ke https://
curl -sI https://7bintang-mart.wan-client.com/up   | head -1   # HTTP/2 200
curl -sI https://7bintang-mart.wan-client.com/login | grep -iE 'strict-transport|x-frame|x-content-type|referrer|content-encoding'
curl -s  -o /dev/null -w '%{http_code}\n' https://7bintang-mart.wan-client.com/.env   # 403 atau 404, jangan 200
curl -s  -o /dev/null -w '%{http_code}\n' https://7bintang-mart.wan-client.com/index.php/../.env
```

Lalu di browser:

1. **Halaman login.** Buka `https://7bintang-mart.wan-client.com`: halaman login tampil dengan gembok HTTPS.
2. **Login gagal.** Login dengan password salah: muncul pesan "Username atau password salah.".
3. **Login OWNER.** Login dengan OWNER dari langkah 12: dashboard tampil.
4. **Upload RMS 2.** Di Pengaturan → Import RMS 2, upload paket hasil `Pos.Rms2Export` (`.zip`, maksimal 50 MB). Dry run selesai tanpa error 413 atau 504. Ini hanya dry run: jangan klik **Impor** kalau belum waktunya.

Di server:

```bash
cd /var/www/pos-hq/src/hq
sudo -u poshq php8.4 artisan about --only=environment     # production, debug OFF, cache config/route/view: CACHED
sudo -u poshq php8.4 artisan pos:migrate --status         # tidak ada skrip pending
sudo -u poshq php8.4 artisan schedule:list                # pos:stock-integrity 02:00
sudo systemctl start pos-hq-backup && ls -lh /var/backups/pos-hq/   # satu file pos_hq-....sql.gz
journalctl -u pos-hq-backup -n 20 --no-pager                        # "done: ..."
tail -n 20 storage/logs/laravel-*.log 2>/dev/null; tail -n 20 /var/log/nginx/pos-hq.error.log
```

Pastikan aplikasi lain tidak terganggu:

```bash
systemctl status nginx php8.4-fpm --no-pager   # active (running), semua pool ada
sudo nginx -t
```

Buka juga domain aplikasi lain di browser dan pastikan semuanya masih normal.

Uji kualitas HTTPS di <https://www.ssllabs.com/ssltest/> dengan domain di atas. Target nilai A.

Menghubungkan node toko ke HQ: isi alamat HQ `https://7bintang-mart.wan-client.com` saat memasang PC Server toko (`docs/install-store.md`).

## 14. Deploy versi berikutnya

Di laptop, naikkan versi di `src/node/Directory.Build.props` (`<Version>`, sama untuk installer toko), commit, lalu buat tag rilis dan push:

```bash
git tag v1.0.1 && git push origin v1.0.1
```

Lalu di server:

```bash
sudo -u poshq -H /var/www/pos-hq/deploy/hq/deploy.sh v1.0.1
```

Selama deploy (biasanya 1–3 menit), situs menampilkan mode maintenance (503) dan node toko mencoba sync lagi nanti. Riwayat deploy tercatat di `src/hq/storage/logs/deploy.log`.

Kalau deploy gagal, situs **tetap** dalam mode maintenance supaya kode atau skema yang setengah jadi tidak dipakai. Ada dua jalan:

- **Perbaiki lalu ulangi.** Perbaiki penyebabnya, lalu jalankan `deploy.sh` lagi.
- **Kembali ke versi sebelumnya.** Jalankan `deploy.sh v1.0.0`.

Migrasi skema hanya maju. Kalau sebuah migrasi harus dibatalkan, pulihkan backup (langkah 15).

Jangan mengedit file di server: `deploy.sh` menolak berjalan kalau ada perubahan lokal. Semua perubahan lewat repo.

Kalau file di `deploy/hq/` berubah (Nginx, pool, unit systemd), deploy **tidak** menyalinnya otomatis. Salin ulang file yang berubah seperti di langkah 7, 10, atau 11, lalu jalankan `-t` dan reload, atau `daemon-reload`.

## 15. Backup: menyalin ke luar server dan memulihkan

Backup harian ada di `/var/backups/pos-hq/pos_hq-YYYYMMDD-HHMMSS.sql.gz`:

- dibuat dengan `/opt/mysql84/bin/mysqldump --single-transaction` (kredensial dari `/etc/pos-hq/backup.cnf`, versi server dicek harus 8.4.x), yaitu snapshot konsisten tanpa mengunci tabel, jadi aplikasi tetap berjalan;
- dicek utuh (`gzip -t` dan baris penutup dump);
- disimpan 14 hari di server.

Backup yang hanya ada di server ikut hilang kalau server rusak, jadi **salin ke luar server setiap hari**.

**Cara yang disarankan: komputer lain menarik backup.** Server tidak menyimpan kredensial ke tempat tujuan.

1. Di komputer tujuan (Linux, WSL di Windows, atau NAS), buat key khusus:

   ```bash
   ssh-keygen -t ed25519 -N "" -f ~/.ssh/pos-hq-backup
   ```

2. Di server, izinkan key itu **hanya membaca** folder backup. Ganti `ISI-PUBLIC-KEY` dengan isi `~/.ssh/pos-hq-backup.pub`:

   ```bash
   sudo -u poshq -H bash -c 'echo "command=\"/usr/bin/rrsync -ro /var/backups/pos-hq\",restrict ISI-PUBLIC-KEY" >> ~/.ssh/authorized_keys'
   ```

   Di beberapa paket, `rrsync` ada di `/usr/share/doc/rsync/scripts/rrsync`. Salin ke `/usr/local/bin` lalu `chmod 755`.

3. Di komputer tujuan, jadwalkan setiap hari setelah pukul 02:00 WIB (cron atau Task Scheduler):

   ```bash
   rsync -av -e "ssh -i ~/.ssh/pos-hq-backup" poshq@7bintang-mart.wan-client.com: /data/backup/pos-hq/
   ```

   Tanpa `--delete`, salinan di luar server disimpan lebih lama dari 14 hari. Atur pembersihannya di komputer tujuan.

**Alternatif lain:**

- **Cloud.** Pakai `rclone` (Google Drive, S3, dan sebagainya) dari server dengan akun khusus backup.
- **Salin manual.** Untuk sesekali, dari laptop: `scp poshq@...:/var/backups/pos-hq/pos_hq-YYYYMMDD-*.sql.gz .`

Untuk `scp`, `poshq` perlu key SSH biasa (tanpa `rrsync`).

**Uji pemulihan minimal sebulan sekali** ke database terpisah. Database produksi tidak disentuh:

```sql
-- sebagai admin MySQL 8.4: /opt/mysql84/bin/mysql --no-defaults -h 127.0.0.1 -P 3307 -u root -p
CREATE DATABASE pos_hq_restore_test CHARACTER SET utf8mb4;
```

```bash
zcat /var/backups/pos-hq/pos_hq-YYYYMMDD-HHMMSS.sql.gz \
  | sed -e 's/^CREATE DATABASE .*`pos_hq`.*$//' -e 's/^USE `pos_hq`;$/USE `pos_hq_restore_test`;/' \
  | /opt/mysql84/bin/mysql --no-defaults -h 127.0.0.1 -P 3307 -u root -p
/opt/mysql84/bin/mysql --no-defaults -h 127.0.0.1 -P 3307 -u root -p -e "SELECT COUNT(*) FROM pos_hq_restore_test.users; DROP DATABASE pos_hq_restore_test;"
```

Untuk memulihkan produksi setelah bencana:

1. `php artisan down`;
2. impor dump ke `pos_hq`: `zcat FILE.sql.gz | /opt/mysql84/bin/mysql --no-defaults -h 127.0.0.1 -P 3307 -u root -p` (tanpa sed di atas);
3. pastikan `.env` memakai `APP_KEY` yang sama;
4. `php artisan up`.

## 16. Lokasi penting dan cara melepas

| Apa | Di mana |
|---|---|
| Kode | `/var/www/pos-hq` (git, detached di tag/commit yang di-deploy) |
| Konfigurasi aplikasi | `/var/www/pos-hq/src/hq/.env` |
| Log aplikasi | `src/hq/storage/logs/laravel-YYYY-MM-DD.log` (14 hari), `deploy.log` |
| Log PHP-FPM pool | `/var/log/pos-hq/php-fpm.log`, `php-fpm-slow.log` |
| Log Nginx | `/var/log/nginx/pos-hq.access.log`, `pos-hq.error.log` |
| Log worker / scheduler / backup | `journalctl -u pos-hq-queue`, `-u pos-hq-scheduler`, `-u pos-hq-backup` |
| Nginx | `/etc/nginx/sites-available/pos-hq.conf` (+ symlink di `sites-enabled`) |
| PHP-FPM | `/etc/php/8.4/fpm/pool.d/pos-hq.conf` |
| systemd | `/etc/systemd/system/pos-hq-*.service`, `pos-hq-backup.timer` |
| Kredensial backup | `/etc/pos-hq/backup.cnf` |

Untuk melepas aplikasi tanpa menyentuh aplikasi lain:

1. Matikan unit systemd: `systemctl disable --now pos-hq-queue pos-hq-scheduler pos-hq-backup.timer`.
2. Hapus symlink site, lalu `nginx -t` dan reload Nginx.
3. Hapus file pool, lalu `php-fpm8.4 -t` dan reload PHP-FPM.
4. Hapus unit systemd, lalu `daemon-reload`.
5. Database dan backup baru dihapus setelah ada salinan di luar server.
