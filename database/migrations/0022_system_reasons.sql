-- System reasons (Tugas 17 pendahuluan): a fixed code, never deleted, only the name can change (like payment method
-- RETURN). STOCK_COUNT = "Selisih stok opname" (approved stock counts), OPENING = "Saldo awal" (opening stock).
-- NULL = an ordinary reason (a nullable unique key that means "not applicable", see migration 0011).
ALTER TABLE reasons
  ADD COLUMN code VARCHAR(30) NULL AFTER type,
  ADD UNIQUE KEY uk_reasons_code (code);

-- Existing rows become the system reasons (the oldest matching active row of each).
UPDATE reasons SET code = 'STOCK_COUNT'
WHERE type = 'ADJUSTMENT' AND name = 'Selisih stok opname' AND deleted_at IS NULL
ORDER BY version, id LIMIT 1;

UPDATE reasons SET code = 'OPENING'
WHERE type = 'ADJUSTMENT' AND name LIKE 'Saldo awal%' AND deleted_at IS NULL AND code IS NULL
ORDER BY version, id LIMIT 1;
