-- Tugas 16a: Stok Opname sessions at the node (stock_counts from 0001).

-- Scope FULL (every product at the location) or PARTIAL (scope_filter = {"category_ids": [...]}; no categories = only
-- the products that are counted). A session is counted (possibly from several PCs) while COUNTING, then SUBMITTED.
ALTER TABLE stock_counts
  ADD COLUMN scope        VARCHAR(20) NOT NULL DEFAULT 'FULL' AFTER location_id,
  ADD COLUMN scope_filter JSON        NULL AFTER scope,
  ADD COLUMN submitted_by CHAR(36) CHARACTER SET ascii NULL AFTER submitted_at,
  ADD KEY ix_stock_counts_status (node_id, status),
  ADD CONSTRAINT fk_sc_submitted_by FOREIGN KEY (submitted_by) REFERENCES users (id);

-- One line per product and expiry bucket (expiry_key as in stock_balances). counted_qty is in the base unit; the last
-- entered unit and quantity are kept for display. system_qty is the local balance of that bucket when the line was
-- (re)counted ("Ganti"); "Tambah" adds to counted_qty and keeps it. is_zeroed = "anggap 0" for a product with stock
-- that was not counted.
ALTER TABLE stock_count_lines
  ADD COLUMN expiry_key      DATE AS (COALESCE(expiry_date, '9999-12-31')) STORED AFTER expiry_date,
  ADD COLUMN product_unit_id CHAR(36) CHARACTER SET ascii NULL AFTER product_id,
  ADD COLUMN entered_qty     DECIMAL(18,4) NULL AFTER counted_qty,
  ADD COLUMN is_zeroed       TINYINT(1) NOT NULL DEFAULT 0 AFTER entered_qty,
  ADD UNIQUE KEY uk_scl_bucket (stock_count_id, product_id, expiry_key),
  ADD CONSTRAINT fk_scl_unit FOREIGN KEY (product_unit_id) REFERENCES product_units (id);
