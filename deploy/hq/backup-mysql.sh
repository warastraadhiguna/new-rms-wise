#!/usr/bin/env bash
# POS HQ - MySQL 8.4 backup: one consistent dump (InnoDB, --single-transaction, no table locks,
# the app keeps running), gzip, kept BACKUP_KEEP_DAYS days. Run as poshq by pos-hq-backup.timer.
#
# This server also runs MariaDB 10.6: `mysql`/`mysqldump` on the PATH and mysql.service belong to it.
# MySQL 8.4 is the manual install in /opt/mysql84 (service mysql84.service, 127.0.0.1:3307), so this
# script only uses /opt/mysql84/bin clients, always with --defaults-file (never /etc/mysql/my.cnf of
# MariaDB) plus an explicit host and port, and refuses a server that is not MySQL 8.4.x.
#
# Settings (environment, optional):
#   BACKUP_DIR        default /var/backups/pos-hq
#   BACKUP_KEEP_DAYS  default 14
#   BACKUP_DB         default pos_hq
#   BACKUP_MYCNF      default /etc/pos-hq/backup.cnf  ([client] user, password; owner poshq, mode 600)
#   MYSQL_BIN_DIR     default /opt/mysql84/bin
#   MYSQL_HOST        default 127.0.0.1
#   MYSQL_PORT        default 3307
set -Eeuo pipefail
umask 077

BACKUP_DIR="${BACKUP_DIR:-/var/backups/pos-hq}"
BACKUP_KEEP_DAYS="${BACKUP_KEEP_DAYS:-14}"
BACKUP_DB="${BACKUP_DB:-pos_hq}"
BACKUP_MYCNF="${BACKUP_MYCNF:-/etc/pos-hq/backup.cnf}"
MYSQL_BIN_DIR="${MYSQL_BIN_DIR:-/opt/mysql84/bin}"
MYSQL_HOST="${MYSQL_HOST:-127.0.0.1}"
MYSQL_PORT="${MYSQL_PORT:-3307}"
MYSQL="$MYSQL_BIN_DIR/mysql"
MYSQLDUMP="$MYSQL_BIN_DIR/mysqldump"

log() { printf '%s %s\n' "$(date -u '+%Y-%m-%dT%H:%M:%SZ')" "$*"; }
fail() { log "ERROR: $*" >&2; exit 1; }

[[ "$BACKUP_KEEP_DAYS" =~ ^[1-9][0-9]*$ ]] || fail "BACKUP_KEEP_DAYS must be a positive number"
[[ "$BACKUP_DB" =~ ^[A-Za-z0-9_]+$ ]] || fail "invalid database name: $BACKUP_DB"
[[ "$MYSQL_PORT" =~ ^[0-9]+$ ]] || fail "invalid MYSQL_PORT: $MYSQL_PORT"
[[ -x "$MYSQL" && -x "$MYSQLDUMP" ]] || fail "MySQL 8.4 clients not found in $MYSQL_BIN_DIR"
"$MYSQLDUMP" --version | grep -Eq 'Ver 8\.4\.' || fail "$MYSQLDUMP is not the MySQL 8.4 client: $("$MYSQLDUMP" --version)"

# Credentials only in the .cnf file (never on the command line), readable by its owner alone.
[[ -f "$BACKUP_MYCNF" && -r "$BACKUP_MYCNF" ]] || fail "cannot read $BACKUP_MYCNF"
cnf_owner_mode="$(stat -c '%U %a' "$BACKUP_MYCNF")"
[[ "$cnf_owner_mode" == "$(id -un) 600" ]] \
    || fail "$BACKUP_MYCNF must be owned by $(id -un) with mode 600 (now: $cnf_owner_mode)"

# --defaults-file must come first: only this file is read, no MariaDB option file.
client_args=(--defaults-file="$BACKUP_MYCNF" --host="$MYSQL_HOST" --port="$MYSQL_PORT" --protocol=TCP)

server_version="$("$MYSQL" "${client_args[@]}" --batch --skip-column-names -e 'SELECT VERSION()')" \
    || fail "cannot connect to MySQL at $MYSQL_HOST:$MYSQL_PORT"
[[ "$server_version" =~ ^8\.4\.[0-9]+ && "$server_version" != *MariaDB* ]] \
    || fail "server at $MYSQL_HOST:$MYSQL_PORT is '$server_version', expected MySQL 8.4.x"

mkdir -p "$BACKUP_DIR"

# One backup at a time (a manual run during the timer run waits).
exec 9>"$BACKUP_DIR/.lock"
flock -w 3600 9 || fail "another backup is still running"

stamp="$(date -u '+%Y%m%d-%H%M%S')"
target="$BACKUP_DIR/${BACKUP_DB}-${stamp}.sql.gz"
partial="$target.partial"
trap 'rm -f "$partial"' EXIT

log "backup $BACKUP_DB (MySQL $server_version) -> $target"
# --single-transaction: consistent snapshot of InnoDB tables without locking them.
# --set-gtid-purged=OFF: the dump restores on any server (GTID on or off).
# --no-tablespaces: the backup user needs no PROCESS privilege.
"$MYSQLDUMP" "${client_args[@]}" \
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
