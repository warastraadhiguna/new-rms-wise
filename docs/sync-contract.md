# Sync contract (HQ ⇄ node), version 1

Base URL: `{hq}/api/v1/sync`. JSON (UTF-8). Every request carries `Authorization: Bearer <node token>`; the token
belongs to one node (Toko & Gudang → "Buat token sinkron", shown once, revocable) and every request acts as that node.
Request bodies may be sent with `Content-Encoding: gzip`; responses are gzip-compressed when the request says
`Accept-Encoding: gzip`. Errors: HTTP status + `{ "code": "snake_case", "message": "..." }`
(401 `invalid_token`, 403 `node_inactive`, 413 `batch_too_large`, 422 `invalid_request`, 429 rate limit).

Rules (CLAUDE.md): one owner per row; HQ owns master data, a node owns the documents with its `node_id`;
replicas are read-only; every node document has an outbox row; sync is idempotent.

## Values

Rows travel as they are stored: column name → value. `null`; strings; numbers for integers and booleans (0/1);
decimals as strings (`"12500.0000"`); `DATETIME(3)` as `"2026-11-22 03:15:00.123"` (UTC); `DATE` as `"2026-11-22"`;
JSON columns as their JSON text. Generated columns (VIRTUAL/STORED GENERATED, e.g. `settings.branch_key`) are never sent or
written; columns with DEFAULT CURRENT_TIMESTAMP (`created_at`, `updated_at`) are ordinary data and travel as stored.

## GET /pull?since={version}&limit={n}

Master data changed after `since` (HQ → node), ordered by `version` (one global sequence, see `MasterDataWriter`),
deleted rows included (`deleted_at` set = soft delete at the node too). `limit` default 500, max 1000.

```json
{ "since": 120, "next_since": 618, "safe_version": 900, "has_more": true,
  "changes": [ { "table": "products", "version": 121, "row": { "id": "…", "sku": "…", "version": 121, "deleted_at": null } } ] }
```

- Only versions `<= safe_version` are returned: the last committed `master_version`. Writers hold the
  `master_version` row lock from taking a version until commit, so every version up to the committed value is
  committed; a write still in flight is never skipped — it shows up in a later pull.
- Store the returned `next_since` and ask again while `has_more` is true. When nothing is left,
  `next_since = safe_version`.
- Filtered per node: `prices`, `settings` and `promotions` only with `branch_id` NULL or the node's branch.
- Tables (FK-safe apply order): entities, branches, nodes, locations, roles, users, user_roles, units, categories,
  brands, products, product_units, product_barcodes, prices, promotions, contacts, sales_reps, supplier_products,
  payment_methods, reasons, expense_types, settings, purchase_orders, purchase_order_lines, stock_count_approvals (only the node's own counts). A row arrives with its latest version only, so a later page may
  hold a parent of an earlier page: the node applies a page in one transaction with foreign key checks off (HQ never
  hard-deletes, every parent arrives).
- HQ documents for one node (Part B): `purchase_orders` and `purchase_order_lines` come after `settings`, only for the
  PO's `target_node_id` and only once sent (`sent_at` set; drafts never leave HQ). Sending gives the header and every
  line a version of their own; closing or cancelling a sent PO gives the header a new one. `purchase_order_lines`
  arrive without `unit_price` (purchase prices stay at HQ).

## POST /push

Outbox documents of this node (node → HQ), in outbox order. At most 200 documents and 10 MB (uncompressed) per
request.

```json
{ "documents": [ {
    "outbox_id": 41, "doc_type": "SALE", "doc_id": "0193…", "row_version": 1,
    "occurred_at": "2026-11-22 03:15:00.123", "app_version": "1.0.0",
    "payload": { "format": 2, "node_id": "…", "tables": [
      { "table": "sales", "rows": [ { … } ] }, { "table": "sale_lines", "rows": [ … ] } ] } } ] }
```

Response (always 200 when the request itself is valid; one bad document never fails the others):

```json
{ "results": [ { "outbox_id": 41, "doc_id": "0193…", "status": "accepted" },
               { "outbox_id": 42, "doc_id": "…", "status": "rejected", "code": "foreign_node", "message": "…", "retry": false } ] }
```

Status (HQ checks every foreign key first: anything HQ does not have yet = `missing_reference`, retry; permanent refusals are kept in `sync_rejections` for the "Dokumen Gagal Sinkron" page): `accepted` (stored), `duplicate` (same row_version already stored: nothing done), `stale` (HQ already has a
higher row_version: ignored), `rejected` (with `code`, `message` and `retry`: true = try again later, e.g. a master
row HQ does not know yet; false = never accepted, park it). The node marks `accepted`, `duplicate` and `stale` as sent.

Documents and their tables (`payload.tables`, in this order; each row must belong to the document):

| doc_type | tables |
| --- | --- |
| CASHIER_SHIFT (mutable, row_version) | cashier_shifts |
| SALE | sales, sale_lines, sale_payments, stock_ledger, loyalty_point_ledger |
| SALE_VOID | sale_voids, stock_ledger, loyalty_point_ledger |
| SALE_RETURN | sale_returns, sale_return_lines, stock_ledger, loyalty_point_ledger |
| CART_CANCELLATION | cart_cancellations, cart_cancellation_lines |
| DEVICE_ACTIVATION | device_activations (a PC's activation request; HQ answers with the devices row) |
| LOCATION_TRANSFER | location_transfers, location_transfer_lines, stock_ledger |
| STOCK_ADJUSTMENT | stock_adjustments, stock_adjustment_lines, stock_ledger |
| STOCK_COUNT | stock_counts, stock_count_lines (submitted counts; no ledger) |
| GOODS_RECEIPT | goods_receipts, goods_receipt_lines, stock_ledger (the PO must have been sent to this node and every line must be its line, else `foreign_po` for good) |

Checks: the root row has `id = doc_id` and `node_id` = the token's node; lines point to the root (`sale_id`,
`sale_return_id`, …); ledger rows have `doc_id = doc_id` and the node's `node_id`. Devices are HQ's master data
(Tugas 18b): the node never pushes them; each node pulls only its own `devices` rows (ACTIVE, REJECTED, REVOKED,
linked to the request by `activation_id`). A row may not overwrite a row of another node or another document.
HQ stores the copies in the same tables (upsert) and records `inbound_documents` (one row per doc_id, highest
row_version wins).

## POST /heartbeat

```json
{ "app_version": "1.0.0", "schema_version": "0012_sync.sql", "master_version": 618,
  "pending_outbox": 0, "failed_outbox": 0, "node_time": "2026-11-22 03:15:00.123" }
```

Response: `{ "hq_time": "…", "clock_skew_ms": 1250, "master_version": 900 }` (skew = node clock − HQ clock).

## The node's agent (Pos.NodeService/Sync)

- Outbox rows are pending while `sent_at` and `failed_at` are NULL. `accepted`/`duplicate`/`stale` → `sent_at`.
  `rejected` + `retry` → `attempts + 1`, `last_error`, `next_attempt_at` = now + 10 s × 2^attempts (max 1 hour): the
  other documents keep going. `rejected` without retry → `failed_at` (shown as "gagal"; an admin must look).
  No answer (no internet, timeout, 5xx, 429) → nothing is marked; the same batch goes again (HQ is idempotent).
- Pull: cursor `sync_state.master.version`; each page is applied in ONE transaction together with the new cursor.
- After pulling `nodes`/`branches` the cached node row is reloaded; settings and prices are read per request anyway.
- Rows written before format 2 get their snapshot rebuilt from the stored rows when they are sent.
- Worker: every `Sync:IntervalSeconds` (30); after failures the pause doubles up to `Sync:MaxBackoffSeconds` (300).
