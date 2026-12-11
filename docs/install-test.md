# Menguji installer di Windows Sandbox

Uji ini dilakukan di PC pengembang sebelum installer dikirim ke toko. Windows Sandbox adalah Windows bersih yang
hilang begitu ditutup, sehingga cocok untuk menguji "PC dari nol".

> **Syarat:** Windows 10/11 **Pro, Enterprise, atau Education**, dengan fitur *Windows Sandbox* aktif
> (`Turn Windows features on or off` → *Windows Sandbox*, lalu restart). Edisi **Home tidak punya Sandbox**. Di
> Home (yang juga tidak punya Hyper-V), pakai VM **VirtualBox** dengan Windows 10/11 bersih dan langkah yang sama.
> Petakan folder installer sebagai *shared folder* read-only.

## Persiapan di PC host

1. Bangun dua versi installer agar upgrade bisa diuji:

   ```powershell
   deploy\windows\build-installer.ps1                  # PosTokoSetup-1.0.0.exe
   deploy\windows\build-installer.ps1 -Version 1.0.1   # PosTokoSetup-1.0.1.exe
   ```

   Hasilnya ada di `artifacts\installer\`. Skrip build menghapus folder publish, tetapi tidak menghapus installer
   lama, jadi kedua file tetap ada.

2. Jalankan HQ agar bisa dihubungi dari sandbox:
   1. Jalankan `php artisan serve --host=0.0.0.0 --port=8000` di `src/hq`.
   2. Buka port itu sementara (PowerShell admin):
      `New-NetFirewallRule -DisplayName "POS uji HQ 8000" -Direction Inbound -Protocol TCP -LocalPort 8000 -Action Allow`
   3. Di web HQ, buat node uji **TK09** (Toko & Gudang) beserta **token sinkron**-nya.
   4. Beri admin izin `device.manage`.
   5. Jangan memakai TK01 kalau Node Service dev di host juga sedang sinkron sebagai TK01.

3. Periksa `deploy\windows\sandbox\PosInstallTest.wsb`. `HostFolder` harus menunjuk ke folder repositori ini,
   karena path-nya absolut. File ini memetakan dua folder **read-only**:

   | Di sandbox | Di host |
   | --- | --- |
   | `C:\Installer` | `artifacts\installer` |
   | `C:\TestTools` | `deploy\windows\sandbox` (skrip `setup-mysql.ps1`) |

4. Buka sandbox dengan klik dua kali `PosInstallTest.wsb`.

   Semua langkah di sandbox hilang begitu sandbox ditutup. Karena itu skenario A, C, dan D dijalankan berurutan
   dalam **satu sesi**.

5. Alamat HQ dari dalam sandbox adalah alamat host. Di sandbox jalankan `ipconfig`; *Default Gateway* adalah host,
   misalnya `172.25.80.1`. Jadi URL pusat = `http://172.25.80.1:8000`. URL http diterima installer karena alamat
   itu alamat LAN privat.

## A. PC Server dari nol

1. Pasang MySQL 8.4 di sandbox. Buka PowerShell **sebagai administrator** di sandbox, lalu jalankan:

   ```powershell
   powershell -ExecutionPolicy Bypass -File C:\TestTools\setup-mysql.ps1
   ```

   Skrip ini mengunduh VC++ runtime dan MySQL 8.4.13 (ZIP; versi 8.4 terbaru, sama seperti server), lalu:
   - memasangnya di `C:\Program Files\MySQL\MySQL Server 8.4` dengan `my.ini` berisi InnoDB, utf8mb4, `+00:00`;
   - membuat layanan **MySQL84**;
   - membuat database `pos_tk01` dan user `pos_app` / `Uji-Pos-2026!`.

   Baris terakhir harus menampilkan `InnoDB  utf8mb4  +00:00`.

   Root MySQL di sandbox **tanpa password**. Jangan pernah memakai skrip ini di toko.

2. Jalankan `C:\Installer\PosTokoSetup-1.0.0.exe` dan pilih **PC Server**.
3. Uji pemeriksaan wizard dengan nilai salah dulu:
   - **Password MySQL salah** → muncul *Pengaturan belum benar* dengan error MySQL, dan wizard tetap di halaman.
   - **User `root`** → ditolak.
   - **Kode node `TK-09`** → ditolak.
   - **URL pusat `http://pusat.contoh.com`** (http lewat internet) → ditolak.
   - **URL pusat benar, tetapi HQ di host dimatikan** → hanya *peringatan*; pilih *No* untuk kembali.
4. Isi nilai yang benar, lalu tekan Berikutnya sampai selesai:
   - MySQL: `localhost`, `3306`, `pos_app`, password di atas, `pos_tk01`, `MySQL84`
   - kode node `TK09`, URL pusat, dan token sinkron
5. Periksa hasilnya:
   - `services.msc`: **PosNodeService** *Running*, *Automatic (Delayed Start)*. Di tab *Recovery*, restart diatur
     untuk ketiga kegagalan.
   - `http://localhost:5080/health`: `status` ok, `version` `1.0.0`, database tersambung, sync tidak merah.
   - `C:\ProgramData\PosNodeService\config\appsettings.Local.json` berisi koneksi, `TK09`, dan URL pusat, tetapi
     **tanpa token**. Folder `config`, `keys`, dan `backups` hanya bisa dibuka oleh SYSTEM dan Administrators
     (Properties → Security).
   - `wf.msc`: aturan *POS Node Service (LAN)* (TCP 5080) dan *… discovery (LAN)* (UDP 5081) hanya untuk profil
     **Private** dan *Local subnet*.
   - Dashboard HQ: TK09 muncul dengan heartbeat baru.
6. Buka aplikasi kasir dari ikon *POS Kasir*. Layar **Aktivasi Perangkat** muncul.
   1. Kirim permintaan.
   2. Setujui di HQ (TK09 → Perangkat).
   3. Dalam ≤ 10 detik setelah sinkron, layar login terbuka sendiri.
   4. Login dengan user HQ, lalu buka shift dan lakukan satu penjualan. Nota itu harus muncul di HQ.
7. Restart layanan PosNodeService. Kasir tetap bisa dipakai, dan `logs\node-*.log` mencatat start.

## B. PC Kasir

Sandbox hanya satu sesi, jadi PC Kasir diuji di sesi **baru** dengan Node Service di host sebagai "PC Server".

1. Di host, jalankan Node Service dev yang mendengar di LAN (`dotnet run --project src/node/Pos.NodeService`; `Urls`
   default `http://0.0.0.0:5080`), lalu buka port 5080 sementara di firewall host:

   ```powershell
   New-NetFirewallRule -DisplayName "POS uji node 5080" -Direction Inbound -Protocol TCP -LocalPort 5080 -Action Allow
   ```

2. Buka sandbox baru dan jalankan `PosTokoSetup-1.0.0.exe` → **PC Kasir**. Kosongkan alamat server, lalu
   selesaikan instalasi.
3. Buka aplikasi kasir. Layar **Cari Server Toko** muncul. Pencarian otomatis tidak menemukan server, karena
   broadcast UDP tidak menembus NAT sandbox; hasil ini memang diharapkan dan menguji pesan "tidak ditemukan".
4. Uji alamat:
   - Isi alamat yang salah (`10.255.255.1`) → muncul pesan tidak dapat dihubungi, dan jendela tetap terbuka.
   - Isi alamat host (gateway, misalnya `172.25.80.1`) → tersimpan sebagai `http://172.25.80.1:5080/` di
     `C:\ProgramData\PosDesktop\settings.json`, lalu layar **Aktivasi Perangkat** muncul.
5. Aktivasi:
   1. Kirim permintaan dan setujui di HQ (node dev host).
   2. Pastikan login terbuka sendiri.
   3. Di HQ, **Cabut** perangkat itu. Setelah sinkron, aksi berikutnya di kasir menampilkan "Perangkat ini sudah
      dicabut oleh pusat…" dan aplikasi kembali ke layar aktivasi.
6. Peringatan versi: tutup aplikasi, pasang `PosTokoSetup-1.0.1.exe` (PC Kasir) di sandbox ini, lalu buka
   aplikasi. Node Service di host masih versi 1.0.0, jadi layar login harus menampilkan peringatan versi
   ("Perbarui PC Server").

## C. Upgrade ke versi berikutnya (lanjutan sesi A)

1. Catat dulu jumlah nota dan isi `config\appsettings.Local.json`.
2. Jalankan `C:\Installer\PosTokoSetup-1.0.1.exe`. Hasil yang diharapkan:
   - Wizard **tidak** menanyakan MySQL, node, maupun token.
   - Jenis instalasi dan folder sama dengan sebelumnya.
3. Periksa setelah selesai:
   - `http://localhost:5080/health` → `version` `1.0.1`, layanan *Running*. Kalau versi berikutnya membawa migrasi,
     migrasi itu tercatat di log start.
   - `appsettings.Local.json`, `keys\`, `backups\`, dan data penjualan sama seperti sebelum upgrade.
   - Aplikasi kasir: tidak perlu aktivasi ulang (`C:\ProgramData\PosDesktop\device.dat` tetap), dan tidak ada
     peringatan versi.
   - Login, penjualan baru, dan sinkron ke HQ berjalan.

## D. Uninstall (lanjutan sesi C)

1. Buka *Settings → Apps → POS Toko → Uninstall*.
2. Periksa hasilnya:
   - Layanan **PosNodeService** hilang dari `services.msc`. Kedua aturan firewall POS hilang dari `wf.msc`.
   - Folder program (`C:\Program Files\PosToko`) dan ikon *POS Kasir* hilang.
   - **Data tetap ada**:
     - `C:\ProgramData\PosNodeService\` (config, keys, backups, logs)
     - `C:\ProgramData\PosDesktop\` (`settings.json`, `device.dat`)
     - database `pos_tk01` di MySQL
3. Pasang lagi `PosTokoSetup-1.0.1.exe` (PC Server). Wizard tidak bertanya karena pengaturan masih ada, layanan
   jalan lagi dengan data lama, dan kasir langsung bisa login tanpa aktivasi ulang.

## Setelah uji

- Hapus aturan firewall sementara di host:
  `Remove-NetFirewallRule -DisplayName "POS uji HQ 8000","POS uji node 5080"`.
- Cabut token dan perangkat TK09 di HQ, atau biarkan kalau HQ itu memang HQ dev.
- Catat hasil setiap skenario (lulus/gagal, versi installer) sebelum installer dikirim ke toko.
