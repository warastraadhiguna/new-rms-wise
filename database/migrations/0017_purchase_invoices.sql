-- Tugas 15c: purchase invoices and payables at HQ (tables from 0001, HQ-internal, never synced).

-- Header: discount (diskon) and deduction (potongan) come off the subtotal, then PPN at tax_pct.
-- DRAFT -> POSTED (locked) | CANCELLED (a draft only). A posted invoice is corrected by a reversing invoice
-- (reverses_id, negated lines, posted at once); both then owe nothing.
ALTER TABLE purchase_invoices
  ADD COLUMN deduction_amount DECIMAL(18,4) NOT NULL DEFAULT 0 AFTER discount_amount,
  ADD COLUMN tax_pct          DECIMAL(9,4)  NOT NULL DEFAULT 0 AFTER deduction_amount,
  ADD COLUMN posted_at        DATETIME(3)   NULL AFTER status,
  ADD COLUMN posted_by        CHAR(36) CHARACTER SET ascii NULL AFTER posted_at,
  ADD COLUMN reverses_id      BIGINT        NULL AFTER posted_by,
  ADD COLUMN updated_at       DATETIME(3)   NULL AFTER created_at,
  ADD UNIQUE KEY uk_purchase_invoices_reverses (reverses_id),
  ADD KEY ix_purchase_invoices_status (status, due_date),
  ADD CONSTRAINT fk_pi_posted_by FOREIGN KEY (posted_by)   REFERENCES users (id),
  ADD CONSTRAINT fk_pi_reverses  FOREIGN KEY (reverses_id) REFERENCES purchase_invoices (id);

-- Lines: line_total = qty x unit_price - discount_amount; allocated_discount = the line's share of the header discount
-- and deduction; tax_amount = its share of the PPN. base_unit_cost = (line_total - allocated_discount) / base_qty
-- (PPN is input tax, not cost). Average cost and journals come with the accounting task.
ALTER TABLE purchase_invoice_lines
  ADD COLUMN line_no            SMALLINT      NOT NULL DEFAULT 0 AFTER purchase_invoice_id,
  ADD COLUMN line_total         DECIMAL(18,4) NOT NULL DEFAULT 0 AFTER discount_amount,
  ADD COLUMN allocated_discount DECIMAL(18,4) NOT NULL DEFAULT 0 AFTER line_total;

ALTER TABLE payable_payments
  ADD COLUMN notes TEXT NULL AFTER reference,
  ADD KEY ix_payable_payments_supplier (supplier_id, paid_date);
