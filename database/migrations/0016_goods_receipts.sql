-- Tugas 15b: Terima Barang at the node against a PO (goods_receipts from 0001).

-- One receipt row per PO line and expiry date: line_no keeps the entered order; the damaged quantity of that row goes
-- to the node's DAMAGED location, recorded here so HQ and the stock card never have to guess it.
ALTER TABLE goods_receipt_lines
  ADD COLUMN line_no             SMALLINT NOT NULL DEFAULT 0 AFTER goods_receipt_id,
  ADD COLUMN damaged_location_id CHAR(36) CHARACTER SET ascii NULL AFTER damaged_base_qty,
  ADD CONSTRAINT fk_grl_damaged_location FOREIGN KEY (damaged_location_id) REFERENCES locations (id);

ALTER TABLE goods_receipts
  ADD KEY ix_goods_receipts_received (node_id, received_at);
