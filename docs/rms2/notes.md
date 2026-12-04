# RMS 2 — notes for migration and UI parity

Source: `schema.sql` (SQL Server script of database RMSV2, 31 tables) and static analysis of the
RMS 2.0.0.124 binaries (IL dumps; no full C# source was recovered). The old app is .NET Framework 4.0,
WinForms + DevExpress 17.1, SQL Server Express. All money/qty columns are FLOAT.

## Tables relevant to migration

| RMS 2 table | Meaning | Notes |
| --- | --- | --- |
| tBarang | product | `noBarang` = product code (also used as barcode in practice), `namaBarang`, `noMerek`, `noJenisBarang`, `letakBarang` (shelf), `diskonKe2` (2nd discount %), `isCanPengali`, `statusBarang` (active), `statusInput` |
| tMerek | brand | `diskon` = brand-level discount % |
| tJenisBarang | category | `lokasiJenisBarang` |
| tSatuan | unit | `namaSatuan`, `keteranganSatuan` |
| tPenghubungSatuan | product unit | `noBarang`, `noSatuan`, `jumlah` = conversion to the smallest unit, `hargaJual` = selling price for that unit, `indeks` = order, `isDefault` |
| tStok | stock batch | one row per purchase batch: `stok` = REMAINING qty (updated in place), `hargaBeli`, `tglExpired`, `noShopHolder` = supplier, `noNota` = purchase note, `poin`, `diskon`, `diskon2`, `potongan`, `ppn` |
| tShopHolder | customer AND supplier | `isPelanggan` = 1 customer / 0 supplier, `namaShopHolder`, `namaPerusahaan`, `alamat`, `email`, `noHp`, `rekening`, `isAktif`, `point` (loyalty balance) |
| tSalesman, tSalesmanProduct | supplier sales rep + products | `noShopHolder` = supplier |
| tPerusahaan | company settings (single row) | `namaPerusahaan`, `alamatPerusahaan`, `kotaPerusahaan`, `noTelponPerusahaan`, `footerText1`, `footerText2`, `ppn`, `batasBulanExpired`, `batasBulanJatuhTempoHutang`, `minimalTukarPoint`, `isDiskonMerek`, `stokMinimalTampil`, `messagePenjualan` |
| tKodeUang | price code cipher | columns H1..H9, H0 = letter per digit; X2..X9 = codes for repeated zeros. Used to print cost codes on labels. |
| tUser | user | `passUser` is probably plain text. Do NOT migrate passwords; users are recreated. |

Not migrated (old app keeps the history): tNota, tTransaksi, tRetur, tRincianRetur, tCicilanHutang,
tNotaOrder/tTransaksiOrder, tNotaTemp/tTransaksiTemp, tStokPenyesuaian, tDataPengeluaran,
tDeletedNota, tDeletedStok, tKeteranganBatalPenjualan, tBarangPesanan.

## Field meanings confirmed from the binaries

- `tBarang.isCanPengali`: whether the `*` quantity multiplier is allowed for the product in the sales
  form (`select isCanPengali from tBarang where noBarang=...` runs when `*` is pressed).
  Maps to `products.allow_qty_multiplier`.
- `tNota.isPenjualan`: 1 = sale, 0 = purchase. `caraBayar`: 1 = TUNAI, otherwise credit.
- The stored procedure `updateStockSourceWhenConverting` reads `stok` into a variable and writes it back
  (lost-update race). This plus FLOAT is why old stock figures drift; do not trust `tStok.stok` as opening
  stock. Opening stock comes from a physical count at go-live (see Tugas 17c).
- Stored procedures `Sp_DataPembelian*` build SQL by string concatenation (injection risk). Not reused.

## Sales form (PenjualanForm) shortcuts

| Key | Action |
| --- | --- |
| F1 | product search popup (ShortcutSearchingForm) |
| F6 | pay (BayarNotaForm) |
| F8 | change quantity of selected line |
| F12 | cancel transaction (asks reason) |
| Shift+Del | delete line |
| Ctrl+Shift+O | unlock line delete with SA password |
| `*` then digits | quantity multiplier (if isCanPengali) |
| Esc | close form |

## Payment form (BayarNotaForm), top to bottom

Cara Bayar (TUNAI / DEBIT / KREDIT), Total, [Potongan | Diskon] + value, Grand Total (large),
Bayar (focus starts here), Kembali (large), Keterangan, Referensi. See `form-bayar.png`.

## Receipt (RptNota), printer EPSON TM-T82II 80 mm

Header: company name, address, city. Then no nota, date, cashier. Lines: item name, `qty x price`, subtotal.
Totals: SubTotal, Potongan, Grand Total, Bayar, Kembali. Footer: footerText1, footerText2
(default "Terimakasih Atas Kunjungannya").

## Other screens seen in the binaries

- Form Data Penjualan: date filter + search; columns No Nota, Tanggal Nota, Waktu, Member, Kasir, Cara Bayar,
  Total, Diskon (%), Potongan, Grand Total, Status, Jatuh Tempo, Total Tertanggung, Keterangan;
  buttons Lihat/Cetak [F11], Retur [F12], Hapus [SHF DEL] (SA only). Cashiers limited to H-15.
- Form Data Retur Penjualan: Tambah Retur [F1], Lihat Retur [F11].
- Form Stok Total: Kode Barang, Nama Barang, Jenis Barang, Merek, Letak Barang, Satuan, Stok; Export to File [F8].
- Form Cek Stok: per batch with Tanggal Stok, Tanggal Expired, Supplier, No Nota.
- Form Stok: "(HAMPIR EXPIRED)" / "(SUDAH EXPIRED)" markers.
- Purchasing: Data Pembelian Sementara (drafts), Cetak PO, Jatuh Tempo, Data Angsuran Hutang,
  Retur Pembelian, Wizard Harga / Ubah Harga (review selling prices after purchase), Cetak Label/Barcode,
  Convert Detail Purchase Excel (import purchase lines from Excel).
