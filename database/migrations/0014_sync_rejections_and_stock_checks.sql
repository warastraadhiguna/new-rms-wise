-- Tugas 14: documents HQ refused for good, and stock integrity checks.

-- HQ: every document a node pushed that HQ refused for good (rejected, retry = false). Never deleted: an admin marks it
-- handled with a note, or it is closed by itself when the node sends it again and HQ accepts it. HQ-internal.
CREATE TABLE sync_rejections (
  id                BIGINT        NOT NULL AUTO_INCREMENT,
  node_id           CHAR(36) CHARACTER SET ascii NOT NULL,
  doc_type          VARCHAR(30)   NOT NULL,
  doc_id            VARCHAR(64)   NOT NULL,              -- as sent (may be malformed: that can be the reason)
  row_version       INT           NOT NULL DEFAULT 0,
  outbox_id         BIGINT        NULL,
  doc_number        VARCHAR(40)   NULL,                  -- from the document's root row, for people
  code              VARCHAR(40)   NOT NULL,
  message           TEXT          NOT NULL,
  payload           JSON          NOT NULL,              -- the whole document as received
  attempts          INT           NOT NULL DEFAULT 1,
  first_rejected_at DATETIME(3)   NOT NULL,
  last_rejected_at  DATETIME(3)   NOT NULL,
  resolution        VARCHAR(20)   NULL,                  -- HANDLED (by a person) | ACCEPTED_LATER (sent again, accepted)
  resolved_at       DATETIME(3)   NULL,
  resolved_by       CHAR(36) CHARACTER SET ascii NULL,
  resolution_note   TEXT          NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uk_sync_rejections_doc (node_id, doc_id, row_version),
  KEY ix_sync_rejections_open (resolved_at, last_rejected_at),
  CONSTRAINT fk_srj_node        FOREIGN KEY (node_id)     REFERENCES nodes (id),
  CONSTRAINT fk_srj_resolved_by FOREIGN KEY (resolved_by) REFERENCES users (id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- HQ: stock_balances (a cache of the pushed stock_ledger copies) compared with SUM(stock_ledger). Local, not synced.
CREATE TABLE stock_integrity_runs (
  id              BIGINT        NOT NULL AUTO_INCREMENT,
  checked_at      DATETIME(3)   NOT NULL,
  trigger_source  VARCHAR(20)   NOT NULL,                -- SCHEDULE | MANUAL
  balance_rows    INT           NOT NULL DEFAULT 0,
  mismatch_count  INT           NOT NULL DEFAULT 0,
  mismatches      JSON          NULL,                    -- the first 100 differences
  error           TEXT          NULL,
  PRIMARY KEY (id),
  KEY ix_stock_integrity_runs_checked (checked_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
