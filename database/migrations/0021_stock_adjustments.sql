-- Tugas 16c: Penyesuaian Stok manual at the node.
-- approved_by: the supervisor whose password allowed a line above setting stock.adjust_approval_qty.
-- Lines keep the entered unit and signed quantity next to the base quantity.
ALTER TABLE stock_adjustments
  ADD COLUMN approved_by CHAR(36) CHARACTER SET ascii NULL AFTER created_by,
  ADD KEY ix_stock_adjustments_adjusted (node_id, adjusted_at),
  ADD CONSTRAINT fk_sa_approved_by FOREIGN KEY (approved_by) REFERENCES users (id);

ALTER TABLE stock_adjustment_lines
  ADD COLUMN product_unit_id CHAR(36) CHARACTER SET ascii NULL AFTER product_id,
  ADD COLUMN qty             DECIMAL(18,4) NULL AFTER expiry_date,
  ADD CONSTRAINT fk_sal2_unit FOREIGN KEY (product_unit_id) REFERENCES product_units (id);
