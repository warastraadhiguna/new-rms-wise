#!/usr/bin/env bash
# POS HQ - MySQL 8.4 backup: one consistent dump (InnoDB, --single-transaction, no table locks,
# the app keeps running), gzip, kept BACKUP_KEEP_DAYS days. Run as poshq by pos-hq-backup.timer.
#
# Settings (environment, optional):
#   BACKUP_DIR        default /var/backups/pos-hq
#   BACKUP_KEEP_DAYS  default 14
#   BACKUP_DB         default pos_hq
#   BACKUP_MYCNF      default /etc/pos-hq/backup.cnf  ([client] user, password, host=127.0.0.1, port=3307)
set -Eeuo pipefail
umask 077

BACKUP_DIR="${BACKUP_DIR:-/var/backups/pos-hq}"
BACKUP_KEEP_DAYS="${BACKUP_KEEP_DAYS:-14}"
BACKUP_DB="${BACKUP_DB:-pos_hq}"
BACKUP_MYCNF="${BACKUP_MYCNF:-/etc/pos-hq/backup.cnf}"

log() { printf '%s %s\n' "$(date -u '+%Y-%m-%dT%H:%M:%SZ')" "$*"; }
fail() { log "ERROR: $*" >&2; exit 1; }

[[ "$BACKUP_KEEP_DAYS" =~ ^[1-9][0-9]*$ ]] || fail "BACKUP_KEEP_DAYS must be a positive number"
[[ "$BACKUP_DB" =~ ^[A-Za-z0-9_]+$ ]] || fail "invalid database name: $BACKUP_DB"
[[ -r "$BACKUP_MYCNF" ]] || fail "cannot read $BACKUP_MYCNF"
command -v mysqldump >/dev/null || fail "mysqldump not found"
mkdir -p "$BACKUP_DIR"

# One backup at a time (a manual run during the timer run waits).
exec 9>"$BACKUP_DIR/.lock"
flock -w 3600 9 || fail "another backup is still running"

stamp="$(date -u '+%Y%m%d-%H%M%S')"
target="$BACKUP_DIR/${BACKUP_DB}-${stamp}.sql.gz"
partial="$target.partial"
trap 'rm -f "$partial"' EXIT

log "backup $BACKUP_DB -> $target"
# --single-transaction: consistent snapshot of InnoDB tables without locking them.
# --set-gtid-purged=OFF: the dump restores on any server (GTID on or off).
# --no-tablespaces: the backup user needs no PROCESS privilege.
mysqldump --defaults-extra-file="$BACKUP_MYCNF" \
    --single-transaction --quick --triggers --hex-blob \
    --no-tablespaces --set-gtid-purged=OFF \
    --default-character-set=utf8mb4 --tz-utc \
    --databases "$BACKUP_DB" \
    | gzip -6 > "$partial"

gzip -t "$partial" || fail "compressed file is damaged"
# A complete mysqldump ends with "-- Dump completed".
zcat "$partial" | tail -n 1 | grep -q -- '-- Dump completed' || fail "dump is incomplete"
mv "$partial" "$target"
trap - EXIT
log "done: $(du -h "$target" | cut -f1)"

# Retention: delete backups older than BACKUP_KEEP_DAYS days (only our own files).
find "$BACKUP_DIR" -maxdepth 1 -type f -name "${BACKUP_DB}-*.sql.gz" -mtime "+$((BACKUP_KEEP_DAYS - 1))" -print -delete \
    | while read -r old; do log "deleted old backup $old"; done
