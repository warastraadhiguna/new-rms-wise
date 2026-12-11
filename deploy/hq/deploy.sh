#!/usr/bin/env bash
# POS HQ - deploy one git tag or branch to this server. Safe to run again (same ref = same result).
#
#   sudo -u poshq /var/www/pos-hq/deploy/hq/deploy.sh v1.0.0     # a tag (recommended)
#   sudo -u poshq /var/www/pos-hq/deploy/hq/deploy.sh master     # the tip of a branch on origin (tests only)
#
# Steps: fetch -> maintenance mode -> checkout -> composer (no dev) -> front-end build ->
# pos:migrate + migrate -> pos:setup (new system data) -> config/route/view/event cache ->
# queue:restart -> live again. Needs no root: the queue worker restarts itself through systemd,
# the scheduler starts a fresh process every minute.
#
# If a step fails the site STAYS in maintenance mode (half-updated code or schema must not serve users).
# Fix the cause and run the script again, or bring the old version back: deploy.sh <previous tag>
# (schema migrations only go forward; restore a backup if a migration must be undone).
set -Eeuo pipefail

REPO_DIR="${REPO_DIR:-/var/www/pos-hq}"
APP_DIR="$REPO_DIR/src/hq"
APP_USER="${APP_USER:-poshq}"
PHP="${PHP:-/usr/bin/php8.4}"
COMPOSER_BIN="${COMPOSER_BIN:-composer}"
REF="${1:-}"

log() { printf '\n==> %s\n' "$*"; }
fail() { printf '\nERROR: %s\n' "$*" >&2; exit 1; }

[[ -n "$REF" ]] || fail "usage: $0 <tag or branch>, e.g. $0 v1.0.0"
[[ "$(id -un)" == "$APP_USER" ]] || fail "run as $APP_USER: sudo -u $APP_USER $0 $REF"
[[ "$REF" =~ ^[A-Za-z0-9._/-]+$ ]] || fail "invalid ref: $REF"
[[ -d "$REPO_DIR/.git" ]] || fail "$REPO_DIR is not a git checkout"
[[ -f "$APP_DIR/.env" ]] || fail "$APP_DIR/.env is missing (copy deploy/hq/.env.production.example)"
grep -q '^APP_KEY=base64:' "$APP_DIR/.env" || fail "APP_KEY is empty: php artisan key:generate"
grep -q '^APP_ENV=production' "$APP_DIR/.env" || fail ".env is not APP_ENV=production"

# Node.js for the front-end build: a per-user nvm install (does not touch the other applications) or the system one.
if [[ -s "$HOME/.nvm/nvm.sh" ]]; then
    # shellcheck disable=SC1091
    source "$HOME/.nvm/nvm.sh" >/dev/null
fi
command -v node >/dev/null || fail "node not found (docs/deploy-hq.md: Node.js 22 with nvm)"
node_major="$(node -p 'process.versions.node.split(".")[0]')"
(( node_major >= 22 )) || fail "Node.js 22 or newer needed, found $(node -v)"
"$PHP" -r 'exit(PHP_VERSION_ID >= 80400 && PHP_VERSION_ID < 80500 ? 0 : 1);' || fail "$PHP is not PHP 8.4"
# `php` may be another version on a shared server (update-alternatives): composer and the front-end
# build (wayfinder runs `php artisan`) must use PHP 8.4.
php_bin="$HOME/.local/share/pos-hq/bin"
mkdir -p "$php_bin"
ln -sfn "$PHP" "$php_bin/php"
export PATH="$php_bin:$PATH"
command -v "$COMPOSER_BIN" >/dev/null || fail "composer not found"

cd "$REPO_DIR"
mkdir -p "$APP_DIR/storage/logs" "$APP_DIR/storage/framework"
exec 9>"$APP_DIR/storage/framework/deploy.lock"
flock -n 9 || fail "another deploy is running"

# Local edits on the server would be overwritten or block the checkout: refuse them.
git diff --quiet HEAD -- || fail "the checkout has local changes (git status): commit them in the repo, not on the server"

log "fetch $REF"
git fetch --prune --tags --force origin
if git rev-parse -q --verify "refs/tags/$REF^{commit}" >/dev/null; then
    commit="$(git rev-parse "refs/tags/$REF^{commit}")"
elif git rev-parse -q --verify "refs/remotes/origin/$REF^{commit}" >/dev/null; then
    commit="$(git rev-parse "refs/remotes/origin/$REF^{commit}")"
else
    fail "no tag or branch '$REF' on origin"
fi
echo "commit $commit (now $(git rev-parse HEAD))"

artisan() { (cd "$APP_DIR" && "$PHP" artisan "$@"); }

# Maintenance mode (only when an installed version exists: the first deploy has no vendor/ yet).
went_down=0
if [[ -f "$APP_DIR/vendor/autoload.php" ]]; then
    log "maintenance mode on"
    artisan down --retry=30 --refresh=15 || true
    went_down=1
    # Cached config of the old version must not reach composer's scripts.
    artisan config:clear || true
fi
on_error() {
    local line=$1
    printf '\nERROR: deploy stopped at line %s.\n' "$line" >&2
    if (( went_down )); then
        printf 'The site is still in maintenance mode. Fix the cause and run deploy.sh again,\n' >&2
        printf 'or deploy the previous tag. (php artisan up only when the old code is back in place.)\n' >&2
    fi
}
trap 'on_error $LINENO' ERR

log "checkout $commit"
git -c advice.detachedHead=false checkout --force --detach "$commit"

cd "$APP_DIR"
mkdir -p storage/app/private storage/app/public storage/app/tmp-upload \
    storage/framework/cache/data storage/framework/sessions storage/framework/views bootstrap/cache

log "composer install (no dev)"
php "$(command -v "$COMPOSER_BIN")" install --no-dev --optimize-autoloader --no-interaction --no-progress --prefer-dist

# Clear only the compiled caches; the application cache (login throttle, queue restart signal) stays.
artisan config:clear
artisan route:clear
artisan event:clear
artisan view:clear

log "front-end build"
npm ci --include=dev --no-audit --no-fund
npm run build

log "database migrations"
artisan pos:migrate
artisan migrate --force

log "system data (pos:setup, never overwrites what admins changed)"
artisan pos:setup --no-interaction

log "caches"
artisan config:cache
artisan route:cache
artisan view:cache
artisan event:cache

log "queue worker restarts on the new code"
artisan queue:restart

if (( went_down )); then
    log "maintenance mode off"
fi
artisan up

printf '%s %s %s %s\n' "$(date -u '+%Y-%m-%dT%H:%M:%SZ')" "$(id -un)" "$REF" "$commit" >> storage/logs/deploy.log
log "deployed $REF ($commit)"
