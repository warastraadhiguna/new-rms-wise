-- Tugas 17b: import of RMS 2 master data at HQ (HQ-internal tables, never synced).

-- Opening purchase cost per product (RMS 2: weighted tStok hargaBeli), per base unit. Used by the accounting task and
-- the value estimate of opening stock counts. One row per product; a newer import updates it.
CREATE TABLE opening_costs (
  id             BIGINT        NOT NULL AUTO_INCREMENT,
  product_id     CHAR(36) CHARACTER SET ascii NOT NULL,
  base_unit_cost DECIMAL(18,4) NOT NULL,
  source         VARCHAR(20)   NOT NULL,                -- RMS2
  source_detail  VARCHAR(20)   NULL,                    -- WEIGHTED | LAST (how RMS 2 got it)
  imported_at    DATETIME(3)   NOT NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uk_opening_costs_product (product_id),
  CONSTRAINT fk_oc_product FOREIGN KEY (product_id) REFERENCES products (id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- Old keys → our rows, so importing the same or a newer package updates instead of duplicating.
-- entity: brand, category, unit, product, product_unit, contact, sales_rep.
CREATE TABLE legacy_keys (
  id          BIGINT        NOT NULL AUTO_INCREMENT,
  source      VARCHAR(20)   NOT NULL,                   -- RMS2
  entity      VARCHAR(30)   NOT NULL,
  legacy_code VARCHAR(100)  NOT NULL,
  target_id   CHAR(36) CHARACTER SET ascii NOT NULL,
  created_at  DATETIME(3)   NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  PRIMARY KEY (id),
  UNIQUE KEY uk_legacy_keys (source, entity, legacy_code),
  KEY ix_legacy_keys_target (target_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- Every uploaded package: its dry-run report and whether it was imported.
CREATE TABLE import_runs (
  id           BIGINT        NOT NULL AUTO_INCREMENT,
  source       VARCHAR(20)   NOT NULL,                  -- RMS2
  file_name    VARCHAR(255)  NOT NULL,
  file_sha256  CHAR(64) CHARACTER SET ascii NOT NULL,
  stored_path  VARCHAR(500)  NOT NULL,
  exported_at  DATETIME(3)   NULL,                      -- from the package manifest
  report       JSON          NOT NULL,                  -- the dry run (and, once imported, the import) report
  status       VARCHAR(20)   NOT NULL,                  -- DRY_RUN | IMPORTED
  created_by   CHAR(36) CHARACTER SET ascii NULL,
  created_at   DATETIME(3)   NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  imported_by  CHAR(36) CHARACTER SET ascii NULL,
  imported_at  DATETIME(3)   NULL,
  PRIMARY KEY (id),
  KEY ix_import_runs_created (created_at),
  CONSTRAINT fk_ir_created_by  FOREIGN KEY (created_by)  REFERENCES users (id),
  CONSTRAINT fk_ir_imported_by FOREIGN KEY (imported_by) REFERENCES users (id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
