-- Tugas 18a: the node's daily database backup as reported in the heartbeat (Pos.Shared BackupPolicy):
-- backup_status ok | warning | pending, the last successful backup (UTC) and the last error. Shown on the HQ dashboard.
ALTER TABLE node_heartbeats
  ADD COLUMN backup_status  VARCHAR(20)  NULL AFTER clock_skew_ms,
  ADD COLUMN last_backup_at DATETIME(3)  NULL AFTER backup_status,
  ADD COLUMN backup_error   VARCHAR(200) NULL AFTER last_backup_at;
