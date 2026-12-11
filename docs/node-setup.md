# Setting up a node (store / warehouse) with sync to HQ

> Installing at a store with the installer (PC Server / PC Kasir, MySQL 8.4 settings, tests after install, replacing a
> PC, moving the server): see [install-store.md](install-store.md). This page is the manual / development route.

The Node Service runs on the node's server PC (Windows Service). Its master data comes from HQ; its documents go to HQ.
Sync contract: `docs/sync-contract.md`.

## 1. At HQ

1. Master Data → Toko & Gudang: create the node (e.g. `TK02`, type Toko) — it gets locations DISPLAY and DAMAGED.
2. Pengaturan → Pengguna: give the cashiers a role for this node (or for all nodes).
3. Open the node → **Buat token sinkron**. Copy the token now; it is shown once (a new token revokes the old one,
   "Cabut" revokes it).

## 2. On the node's server PC

1. MySQL 8.4, an EMPTY database (e.g. `pos_tk02`) and a user for it.
2. `appsettings.Local.json` next to the service (git-ignored):

   ```json
   {
     "ConnectionStrings": { "Pos": "Server=localhost;Port=3306;Database=pos_tk02;User=pos_app;Password=..." },
     "Node": { "Code": "TK02" },
     "Sync": { "HqUrl": "https://hq.example.com" }
   }
   ```

3. Store the token (encrypted with DPAPI, machine scope; never in appsettings):
   `Pos.NodeService set-sync-token pos_xxxxxxxx`
   (development: `dotnet run --project src/node/Pos.NodeService -- set-sync-token pos_xxx`).
4. Fill the database from HQ: `Pos.NodeService init-from-hq`. It migrates, refuses a database that already holds
   master data, pulls every master row page by page and marks the node initialized. Until then the node refuses to
   open shifts or save documents (503 `node_not_initialized`).
5. Activate each cashier/admin PC **while the store is online** (activation needs HQ): open the cashier app on that
   PC; the "Aktivasi Perangkat" screen asks for a name (e.g. "Kasir 1") and the type (PC Kasir / PC Admin) and sends
   the request (with the PC's fingerprint) to the Node Service, which forwards it to HQ on the next sync. An HQ admin
   (permission `device.manage`) approves it at Toko & Gudang → (node) → Perangkat. After the next sync, "Periksa
   Status" on the PC receives the device credential once; it is kept with DPAPI (LocalMachine) in
   `%ProgramData%\PosDesktop\device.dat`. Every request to the Node Service carries it (header
   `X-Device-Credential`, login included) together with the PC's fingerprint (`X-Device-Fingerprint`, the same as in the activation request): a credential copied to another computer is refused ("Kredensial perangkat tidak cocok dengan komputer ini"). A PC without a credential only reaches the activation endpoints; while its request waits, the screen checks the status every 10 seconds and opens the login once approved. A device revoked at
   HQ is refused by the node right after the next sync ("Perangkat ini sudah dicabut oleh pusat …") and the app returns
   to Aktivasi Perangkat. Store admins see the requests under Admin → Perangkat (`device.view`).
6. Install and start the Windows service (as administrator):
   `deploy\windows\install-service.ps1 -InstallDir "C:\Program Files\PosNodeService" -MySqlService MySQL84`.
   Service "PosNodeService", delayed automatic start, restarted after a crash or a failed start (also when MySQL is
   not up yet; as a service it first waits up to 180 s, `Database:StartupWaitSeconds`). It listens on
   `http://0.0.0.0:5080` (setting `Urls`); the script opens that port in Windows Firewall for the Private profile and
   the local subnet only. Data under `%ProgramData%\PosNodeService`: `keys` (JWT key, sync token; DPAPI
   LocalMachine, folder for SYSTEM and Administrators only), `logs` (`node-yyyyMMdd.log`, 30 days) and `backups`
   (daily mysqldump at 01:00 branch time, `.sql.gz`, 14 days; section `Backup`, set `Backup:MysqldumpPath` if MySQL is
   not in `C:\Program Files\MySQL\MySQL Server 8.4`). A failed or late backup is a warning in `/health` (`backup`) and
   turns the node yellow on the HQ dashboard ("Backup terakhir").
7. The sync worker pushes the outbox, pulls master data and sends a heartbeat every 30 seconds
   (`Sync:IntervalSeconds`); without internet it backs off up to 5 minutes and catches up by itself. Status: `/health`
   (`sync`) and the cashier status bar ("Sinkron: 2 menit lalu · 0 tertunda", red after `sync.alert_minutes`).

## Replacing an old `pos_dev` (local dev seed) with HQ data

The dev seed (`seed-dev`) creates its own ids for every master row, so they can never match HQ's: a seeded database
cannot be "joined" to HQ. Start over instead:

1. At HQ (`pos_hq_dev`): `php artisan pos:seed-dev` (node TK01, admin/admin123, sample products), then Toko & Gudang →
   TK01 → Buat token sinkron.
2. Stop the Node Service. Keep the old data if wanted (`mysqldump pos_dev > pos_dev_old.sql`), then empty it:
   `DROP DATABASE pos_dev; CREATE DATABASE pos_dev;` (or point `ConnectionStrings:Pos` at a new database).
3. `appsettings.Local.json`: `"Sync": { "HqUrl": "http://127.0.0.1:8000" }` (where `php artisan serve` runs).
4. `dotnet run --project src/node/Pos.NodeService -- set-sync-token pos_...`, then `-- init-from-hq`, then
   activate the cashier PC (step 5 above). On a `*_dev` database only, `-- add-device "Kasir PC 1"` still registers a
   device directly and prints a credential: `Pos.Desktop --set-device-credential <credential>` stores it on the PC.
5. Log in with an HQ user (e.g. admin/admin123; cashiers made at HQ). Sales from now on reach HQ.

Documents sold in the old `pos_dev` stay there; they belong to node ids HQ does not know and are not sent.

## HQ server: scheduled jobs and refused documents

- The HQ server runs `php artisan schedule:run` every minute (cron); it starts the stock integrity check every night at
  02:00 (`pos:stock-integrity`). After upgrading an HQ that already holds pushed documents, run
  `php artisan pos:stock-rebuild` once so HQ's stock balances include them.
- Documents HQ refuses for good appear at HQ under Pengaturan → Dokumen Gagal Sinkron and at the node under
  Admin → Dokumen Gagal Sinkron. Fix the cause (usually at HQ), then "Kirim Ulang" at the node; or mark it handled at
  HQ with a note. Documents that only wait for master data HQ does not have yet are retried by themselves.
