-- Tugas 17c: "Stok Awal" stock counts (go-live). kind = REGULAR (ordinary Stok Opname) or OPENING (the opening balance
-- of a location that never had a stock movement: FULL scope, never blind; after HQ approves, the node adjusts with the
-- system reason OPENING "Saldo awal"). HQ values an OPENING count with opening_costs (RMS 2 purchase price).
ALTER TABLE stock_counts
  ADD COLUMN kind VARCHAR(20) NOT NULL DEFAULT 'REGULAR' AFTER location_id,
  ADD KEY ix_stock_counts_kind (location_id, kind);
