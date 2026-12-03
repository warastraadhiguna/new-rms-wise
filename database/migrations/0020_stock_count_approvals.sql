-- Tugas 16b: an approved stock count adjusts the stock once (one approval = one adjustment).
ALTER TABLE stock_adjustments
  ADD UNIQUE KEY uk_stock_adjustments_count (stock_count_id);
