# Go-live: moving a store from RMS 2 to the new POS

Only master data and opening stock move to the new system (decision 2026-11-20). Old sales, payables and receivables
stay in RMS 2, which is kept read-only for history. Opening stock comes from a **physical count** (Stok Awal), never
from RMS 2's `tStok`.

## Before the day (days ahead)

1. HQ is running and migrated (`php artisan pos:migrate`, `php artisan pos:setup`). The nodes are set up and syncing
   (`docs/node-setup.md`), with their locations (DISPLAY, DAMAGED, storage racks, ...).
2. Users and roles: the counters need `stock.count` at their node; whoever approves at HQ needs `stock.count.approve`.
3. Dry run of the import on a recent copy of RMS 2, to clean the data in RMS 2 while it is still in use:
   - On a PC that reaches the RMS 2 SQL Server:
     `Pos.Rms2Export --connection "Server=...;Database=...;User Id=...;Password=...;TrustServerCertificate=True" --out rms2.zip`
     (read only: it never writes to RMS 2).
   - HQ → **Pengaturan → Import RMS 2** → upload `rms2.zip`. The dry run changes nothing and lists what would be created,
     updated and skipped, plus the problems (duplicate codes, products without units, conversion 0, price 0/negative,
     blank names, unclear base unit) and the brand/second discounts to be made into promotions later.
   - Fix what the report shows **in RMS 2**, export again, repeat until the report is acceptable. Importing is
     idempotent (by the old codes), so an early import can be refreshed later with a newer package.
4. Print the count sheets if wanted (node → Stok Opname → Lembar Hitung [F8], after the products are imported).

## The day

1. **Stop RMS 2.** Last sale, close the shift. No more sales, receipts or transfers in RMS 2 from this moment.
2. **Final export and import.** Export RMS 2 again (`Pos.Rms2Export ... --out rms2-final.zip`), upload it at HQ, check
   the dry-run report, then **Impor**. Prices, products, units, contacts, receipt settings and the opening costs
   (RMS 2 purchase prices, used to value the opening stock) are now at HQ. Let the nodes sync (they pull the master
   data on their next cycle; check the product search on a node).
3. **Count every location** at each node (WPF client → Stok → Stok Opname):
   - Choose the location, tick **Stok Awal**, **Sesi Baru [F2]**. Stok Awal is always the whole location and is never
     blind. It is only allowed for a location that never had a stock movement, one at a time per location.
   - Scan and count everything (any unit; expiry date for products that track it). Several PCs can count the same
     session. A product scanned again asks Tambah or Ganti.
   - **Ajukan [F6]** when the location is done. Do one session per location (DISPLAY, storage, DAMAGED if it holds goods).
4. **HQ approves** (HQ → Stok → Stok Opname): each Stok Awal shows the counted quantities and their estimated value at
   the RMS 2 opening cost ("harga pokok awal dari RMS 2"; products without a cost are counted as "baris tanpa harga").
   Check the totals against RMS 2's last stock value, then **Setujui**, or **Tolak** with a note (the node then counts
   that location again with a new Stok Awal session).
5. The node pulls the decision on its next sync and posts the opening balance: one stock adjustment per approved count
   with the system reason **Saldo awal** (OPENING). Check a few products in Kartu Stok.
6. **Start selling** with the new POS. Products that were not counted have no stock; negative stock is allowed, so
   sales are never blocked, and a later ordinary Stok Opname corrects them.

## Notes

- Sales before the approval arrives are allowed: the opening adjustment adds exactly what was counted (counted − 0),
  so goods sold in between stay sold.
- Once a location has any stock movement (a sale, a receipt, an approved Stok Awal), a new Stok Awal is refused there;
  use an ordinary Stok Opname instead.
- Passwords are not migrated: create the users in the new system (Pengaturan → Pengguna).
