-- Tugas 18b: device activation (replaces the plain X-Device-Id header).
--
-- 1. A cashier/admin PC asks its node: device_activations (owned by the node, pushed to HQ as DEVICE_ACTIVATION).
-- 2. HQ decides by writing the devices row (owned by HQ, master data pulled by that node only): ACTIVE (approved),
--    REJECTED, later REVOKED. devices.activation_id links the decision to the request.
-- 3. The node hands the PC its secret credential once (device_credentials, local to the node, never synced: only
--    SHA-256 hashes of the claim secret and of the credential). Every request carries "<device id>.<secret>".
CREATE TABLE device_activations (
  id            CHAR(36) CHARACTER SET ascii NOT NULL,
  node_id       CHAR(36) CHARACTER SET ascii NOT NULL,
  name          VARCHAR(100) NOT NULL,
  type          VARCHAR(20)  NOT NULL,                 -- CASHIER_PC | ADMIN_PC
  fingerprint   VARCHAR(128) NOT NULL,                 -- SHA-256 of the PC's machine id
  machine_name  VARCHAR(100) NULL,
  app_version   VARCHAR(20)  NULL,
  requested_at  DATETIME(3)  NOT NULL,
  created_at    DATETIME(3)  NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  row_version   INT          NOT NULL DEFAULT 1,
  PRIMARY KEY (id),
  KEY ix_device_activations_node (node_id, requested_at),
  CONSTRAINT fk_da_node FOREIGN KEY (node_id) REFERENCES nodes (id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE device_credentials (
  id             BIGINT       NOT NULL AUTO_INCREMENT,
  activation_id  CHAR(36) CHARACTER SET ascii NOT NULL,
  claim_hash     CHAR(64) CHARACTER SET ascii NOT NULL,  -- the PC proves it made the request
  device_id      CHAR(36) CHARACTER SET ascii NULL,      -- set when the credential is issued
  secret_hash    CHAR(64) CHARACTER SET ascii NULL,
  issued_at      DATETIME(3)  NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uk_device_credentials_activation (activation_id),
  KEY ix_device_credentials_device (device_id),
  CONSTRAINT fk_dc_activation FOREIGN KEY (activation_id) REFERENCES device_activations (id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- One decision per request (devices made before activation existed have no request: their own id is the key).
ALTER TABLE devices
  ADD COLUMN activation_id  CHAR(36) CHARACTER SET ascii NULL AFTER node_id,
  ADD COLUMN activation_key CHAR(36) CHARACTER SET ascii AS (COALESCE(activation_id, id)) STORED AFTER activation_id,
  ADD COLUMN notes          VARCHAR(300) NULL AFTER approved_at,
  ADD UNIQUE KEY uk_devices_activation (activation_key);
