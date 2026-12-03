-- Tugas 15 corrections: PPN in the cost for non-PKP businesses, damaged goods invoiced only on purpose, void of
-- payable payments by a reversing document.

-- tax.pkp at the moment the invoice was calculated: 1 = PPN is part of base_unit_cost (not PKP), 0 = input tax.
ALTER TABLE purchase_invoices
  ADD COLUMN tax_in_cost TINYINT(1) NOT NULL DEFAULT 0 AFTER tax_pct;

-- GOOD = the good quantity of the receipt line (the default); DAMAGED = its damaged quantity, invoiced only when
-- ticked on purpose, with a note (e.g. "supplier tetap menagih, klaim terpisah").
ALTER TABLE purchase_invoice_lines
  ADD COLUMN qty_kind VARCHAR(10)  NOT NULL DEFAULT 'GOOD' AFTER goods_receipt_line_id,
  ADD COLUMN notes    VARCHAR(300) NULL AFTER base_unit_cost;

-- A void is a new payment with negated amount and allocations pointing at the original (once per payment).
ALTER TABLE payable_payments
  ADD COLUMN reverses_id BIGINT NULL AFTER notes,
  ADD UNIQUE KEY uk_payable_payments_reverses (reverses_id),
  ADD CONSTRAINT fk_pp_reverses FOREIGN KEY (reverses_id) REFERENCES payable_payments (id);
