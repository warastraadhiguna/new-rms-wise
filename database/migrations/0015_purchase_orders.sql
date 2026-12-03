-- Tugas 15a: purchase orders at HQ, pulled by the target node once sent.

-- Who sent / closed / cancelled the PO and why. A PO is DRAFT (HQ only) -> SENT (pulled by the target node) ->
-- CLOSED (complete, or closed by HQ with a reason) | CANCELLED (a draft, or a sent PO nothing was received against).
-- The received quantity is never stored here: it is the sum of the goods_receipt_lines the node pushed.
ALTER TABLE purchase_orders
  ADD COLUMN sent_at      DATETIME(3)  NULL AFTER status,
  ADD COLUMN sent_by      CHAR(36) CHARACTER SET ascii NULL AFTER sent_at,
  ADD COLUMN closed_at    DATETIME(3)  NULL AFTER sent_by,
  ADD COLUMN closed_by    CHAR(36) CHARACTER SET ascii NULL AFTER closed_at,
  ADD COLUMN close_reason VARCHAR(300) NULL AFTER closed_by,
  ADD COLUMN updated_at   DATETIME(3)  NULL AFTER created_at,
  ADD KEY ix_purchase_orders_node (target_node_id, status),
  ADD KEY ix_purchase_orders_supplier (supplier_id, order_date),
  ADD CONSTRAINT fk_po_sent_by   FOREIGN KEY (sent_by)   REFERENCES users (id),
  ADD CONSTRAINT fk_po_closed_by FOREIGN KEY (closed_by) REFERENCES users (id);

-- Lines are pulled too, so they carry their own version (one per row: the pull cursor needs unique versions).
-- The purchase price never reaches a node (docs/decisions.md, Tahap 2 / 9a): HQ leaves unit_price out of the pull,
-- and the node keeps the default 0.
ALTER TABLE purchase_order_lines
  MODIFY COLUMN unit_price DECIMAL(18,4) NOT NULL DEFAULT 0,
  ADD COLUMN version BIGINT NOT NULL DEFAULT 0,
  ADD KEY ix_purchase_order_lines_version (version);
