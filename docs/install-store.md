# Pemasangan di Toko

Panduan ini untuk teknisi yang memasang POS di toko atau gudang (sebuah *node*). Satu installer
(`PosTokoSetup-<versi>.exe`) dipakai untuk semua PC. Installer itu dibuat dengan `deploy\windows\build-installer.ps1`.
Ada dua pilihan saat memasang:

| Pilihan | Untuk | Isi |
| --- | --- | --- |
| **PC Server** | satu PC per toko yang selalu menyala | Node Service (layanan Windows) + aplikasi kasir |
| **PC Kasir** | PC kasir/admin lainnya | aplikasi kasir saja |

Program sudah *self-contained* (64-bit), jadi .NET tidak perlu dipasang terpisah. Yang perlu dipasang sendiri
hanya MySQL 8.4 di PC Server (rilis 8.4 terbaru: **8.4.13 atau lebih baru**, sama seperti server pusat).

> **Perangkat dipasang saat online.** Setiap PC (termasuk aplikasi kasir di PC Server) harus diaktivasi. Permintaan
> aktivasi dikirim ke pusat dan disetujui admin pusat, jadi PC Server harus tersambung ke internet saat itu.
> Setelah aktif, toko tetap bisa berjualan tanpa internet.

## 1. Persiapan

Siapkan dari admin pusat (web HQ):

1. Node toko sudah dibuat di **Master Data → Toko & Gudang** (misalnya `TK01`), lengkap dengan lokasinya.
2. **Token sinkron**: buka node itu → **Buat token sinkron**. Token diawali `pos_` dan hanya tampil sekali.
3. URL pusat, misalnya `https://pusat.contoh.com`.
4. Admin pusat yang punya izin `device.manage` dan siap menyetujui perangkat. Admin toko perlu `device.view`
   kalau ingin melihat status perangkat di menu Admin → Perangkat.

Siapkan juga di toko:

- PC Server: Windows 10/11 64-bit, IP tetap di LAN (misalnya `192.168.1.10`, atur di router atau di Windows), dan
  tidak tidur atau hibernasi.
- Jaringan Windows di semua PC diset **Private**, bukan Public. Aturan firewall POS hanya berlaku untuk profil
  Private dan subnet lokal.

## 2. Memasang MySQL 8.4 di PC Server

1. Unduh **MySQL 8.4 LTS versi terbaru (8.4.13 atau lebih baru)** untuk Windows dari dev.mysql.com (MySQL Installer). Pilih *Server only* lalu *Standalone MySQL Server*.
   - Jalankan sebagai layanan Windows bernama `MySQL84`, otomatis start saat Windows menyala. Nama ini diisi di
     installer POS (disimpan, sehingga install ulang tetap membuat Node Service menunggu MySQL).
   - Port 3306. **Jangan** buka port ini di firewall, karena hanya Node Service di PC ini yang memakai MySQL.
   - Buat password root yang kuat, lalu simpan di tempat aman. Password root tidak dipakai POS.
2. Tambahkan setting wajib di `C:\ProgramData\MySQL\MySQL Server 8.4\my.ini`, di bagian `[mysqld]`:

   ```ini
   default-storage-engine=InnoDB
   character-set-server=utf8mb4
   collation-server=utf8mb4_0900_ai_ci
   default-time-zone='+00:00'
   ```

   Setelah itu restart layanan `MySQL84` (services.msc).
3. Buat database dan user aplikasi. Login dengan `mysql -u root -p` lalu jalankan:

   ```sql
   CREATE DATABASE pos_tk01 CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
   CREATE USER 'pos_app'@'localhost' IDENTIFIED BY 'password-kuat-di-sini';
   GRANT ALL PRIVILEGES ON pos_tk01.* TO 'pos_app'@'localhost';
   ```

4. Periksa hasilnya:

   ```sql
   SELECT @@default_storage_engine, @@character_set_server, @@global.time_zone;
   ```

   Hasil yang benar: `InnoDB`, `utf8mb4`, `+00:00`.

   Semua waktu disimpan dalam UTC; layar menampilkannya dalam zona waktu cabang. Node Service menolak berjalan
   kalau ada tabel yang bukan InnoDB.

## 3. Urutan pemasangan

### PC Server

1. Jalankan `PosTokoSetup-<versi>.exe` sebagai administrator, lalu pilih **PC Server**.
2. Halaman **Database MySQL**: isi alamat (`localhost`), port (`3306`), user aplikasi (`pos_app`, bukan root),
   password, nama database (`pos_tk01`), dan nama layanan MySQL (`MySQL84`).
3. Halaman **Toko dan Pusat**: isi kode node (`TK01`), URL pusat, dan token sinkron.
4. Tekan **Berikutnya**. Installer menguji pengaturan sebelum lanjut:
   - **Error** (wizard tidak bisa lanjut): koneksi MySQL, versi MySQL, atau database bukan utf8mb4.
   - **Peringatan** (boleh lanjut): pusat tidak terjangkau, MySQL default bukan InnoDB, atau time zone bukan `+00:00`.
5. Installer kemudian:
   - menyimpan pengaturan di `%ProgramData%\PosNodeService\config` (hanya SYSTEM dan Administrators);
   - menyimpan token sinkron dengan DPAPI;
   - mengisi database dari pusat (`init-from-hq`);
   - memasang layanan **PosNodeService** (start otomatis, restart otomatis kalau crash);
   - membuka port TCP 5080 dan UDP 5081 hanya untuk jaringan Private dan subnet lokal.
6. Di akhir, buka aplikasi kasir. Layar **Aktivasi Perangkat** muncul; lanjutkan ke langkah *Aktivasi* di bawah.

### PC Kasir

1. Jalankan installer sebagai administrator, lalu pilih **PC Kasir**.
2. Isi **Alamat PC Server** (misalnya `192.168.1.10`). Kalau dikosongkan, aplikasi akan **mencari otomatis** di
   jaringan saat pertama dibuka (layar *Cari Server Toko*: pilih server lalu tekan **Pakai**).
3. Buka aplikasi kasir, lalu lanjutkan ke *Aktivasi*.

### Aktivasi (setiap PC)

1. Di layar **Aktivasi Perangkat**, isi nama perangkat (misalnya `Kasir 1`), pilih jenis (PC Kasir / PC Admin),
   lalu tekan **Kirim Permintaan**.
2. Admin pusat membuka **Toko & Gudang → (node) → Perangkat**, lalu menekan **Setujui**. Untuk menolak, admin
   pusat wajib mengisi alasan.
3. Status di PC diperiksa otomatis setiap 10 detik. Begitu disetujui (setelah server toko sinkron), layar login
   terbuka sendiri.

Kredensial perangkat terikat ke PC itu. Menyalin file dari PC lain tidak akan berfungsi.

## 4. Uji setelah pasang

1. Di PC Server, buka `http://localhost:5080/health`. Hasil yang benar:
   - `status` = `ok`
   - `database` tersambung
   - `sync` tidak merah
   - `version` sama dengan versi installer
2. Di PC Kasir, buka `http://192.168.1.10:5080/health` (alamat PC Server). Kalau gagal, periksa jaringan
   (harus Private), IP PC Server, dan firewall.
3. Di web HQ, dashboard harus menampilkan node ini hijau dengan heartbeat baru. Kolom *Backup terakhir* terisi
   keesokan harinya.
4. Login di aplikasi kasir. Peringatan versi tidak boleh muncul; kalau muncul, samakan versi installer di semua PC.
5. Lakukan transaksi uji kecil. Status bar harus menunjukkan "Sinkron: … · 0 tertunda", dan nota itu harus muncul
   di HQ.
6. Restart PC Server. Layanan PosNodeService harus menyala sendiri (services.msc), dan kasir bisa login lagi tanpa
   tindakan apa pun.
7. Cabut internet sebentar dan pastikan penjualan tetap jalan. Setelah tersambung lagi, data harus terkirim ke
   pusat.

## 5. Upgrade

Jalankan installer versi baru di setiap PC dengan pilihan yang sama. Installer:

- tidak menanyakan ulang pengaturan;
- menghentikan layanan, mengganti program, lalu menyalakan layanan lagi;
- mempertahankan konfigurasi, kunci, kredensial perangkat, data, dan backup;
- membuat migrasi database berjalan otomatis saat layanan start.

Upgrade PC Server lebih dulu, lalu semua PC Kasir. Aplikasi kasir memperingatkan kalau versinya berbeda dengan
Node Service.

## 6. Mengganti PC (kasir)

Contoh kasus: PC rusak, hilang, atau diganti baru.

1. Admin pusat membuka **Toko & Gudang → (node) → Perangkat**, lalu menekan **Cabut** pada perangkat lama
   (isi alasan, misalnya "PC rusak"). Setelah server toko sinkron, kredensial lama ditolak.
2. Pasang PC baru dengan pilihan **PC Kasir** (bagian 3).
3. Aktivasi PC baru saat toko online, lalu admin pusat menyetujuinya.

Printer dan lebar struk diatur di `%ProgramData%\PosDesktop\settings.json` di PC baru.

## 7. Memindahkan PC Server

Data toko ada di MySQL PC Server. Pindahkan dengan backup terbaru supaya tidak ada transaksi yang hilang.

1. **Backup terakhir di PC lama**:
   1. Minta semua kasir logout.
   2. Hentikan layanan `PosNodeService` (services.msc), supaya tidak ada transaksi baru.
   3. Buat dump:

      ```bat
      "C:\Program Files\MySQL\MySQL Server 8.4\bin\mysqldump.exe" -u pos_app -p --single-transaction --routines --triggers --no-tablespaces pos_tk01 > D:\pos_tk01_pindah.sql
      ```

   Backup harian otomatis (`%ProgramData%\PosNodeService\backups\*.sql.gz`) hanya berisi data sampai pukul 01:00,
   jadi jangan dipakai untuk pindah kecuali PC lama sudah mati.
2. **PC baru**: pasang MySQL 8.4 dengan setting yang sama (bagian 2), termasuk database kosong dan user `pos_app`.
3. **Restore** ke PC baru:

   ```bat
   "C:\Program Files\MySQL\MySQL Server 8.4\bin\mysql.exe" -u pos_app -p pos_tk01 < D:\pos_tk01_pindah.sql
   ```

   Kalau terpaksa memakai backup harian `.sql.gz`, ekstrak dulu (misalnya dengan 7-Zip), lalu restore file `.sql`
   hasilnya dengan cara yang sama.
4. **Token sinkron baru**: di HQ, cabut token lama lalu buat token baru untuk node ini. Token lama terenkripsi
   DPAPI di PC lama dan tidak bisa dipindahkan.
5. **Pasang "PC Server"** di PC baru dengan kode node yang sama dan token baru. Pesan bahwa `init-from-hq` tidak
   jalan karena database sudah berisi data itu normal, abaikan. Migrasi berjalan saat layanan start.
6. Beri PC baru **IP yang sama** dengan PC lama. Kalau IP-nya berbeda, ubah `node_service_url` di
   `%ProgramData%\PosDesktop\settings.json` setiap PC Kasir (atau kosongkan nilainya agar dicari otomatis).
7. **Aktivasi ulang**:
   - Aplikasi kasir di PC Server baru wajib diaktivasi (PC baru).
   - Di HQ, cabut perangkat PC Server lama.
   - PC Kasir lain tetap memakai kredensialnya. Kalau ada yang ditolak, aktivasi ulang PC itu.
8. Jalankan uji di bagian 4. Matikan PC lama dan simpan disknya sampai toko berjalan normal beberapa hari.

Setelah pindah, semua pengguna login ulang, karena kunci login dibuat baru di PC Server baru.

## 8. Masalah umum

| Gejala | Periksa |
| --- | --- |
| Kasir: "Node Service tidak dapat dihubungi" | PC Server menyala; layanan PosNodeService *Running*; jaringan Private; IP di settings.json |
| Server tidak ditemukan otomatis | Jaringan Public atau beda subnet; isi alamat manual |
| "Perangkat ini sudah dicabut oleh pusat" | PC dicabut di HQ; aktivasi ulang kalau memang masih dipakai |
| "Kredensial perangkat tidak cocok dengan komputer ini" | File kredensial disalin dari PC lain; aktivasi PC ini |
| Aktivasi lama tidak disetujui | PC Server harus online; admin pusat menyetujui di Perangkat; tunggu sinkron (±30 detik) |
| Layanan tidak start | Log di `%ProgramData%\PosNodeService\logs\node-YYYYMMDD.log`; MySQL84 menyala; pengaturan di `...\config` |
| Backup kuning di dashboard HQ | Path mysqldump (`Backup:MysqldumpPath`); ruang disk; log |
