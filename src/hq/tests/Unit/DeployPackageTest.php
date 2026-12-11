<?php

use App\Http\Controllers\Settings\Rms2ImportController;

/*
| deploy/hq (production server files) stays in step with the app: env keys, upload limits, paths.
*/

function deployFile(string $relative): string
{
    $path = dirname(__DIR__, 4).'/deploy/hq/'.$relative;
    expect(is_file($path))->toBeTrue("missing deploy/hq/{$relative}");

    return (string) file_get_contents($path);
}

/** @return array<string, string> */
function envKeys(string $contents): array
{
    preg_match_all('/^([A-Z0-9_]+)=(.*)$/m', $contents, $m);

    return array_combine($m[1], $m[2]);
}

function megabytes(string $value): int
{
    expect($value)->toMatch('/^\d+[mM]$/');

    return (int) $value;
}

it('lists every key of .env.example in .env.production.example with production values', function () {
    $production = envKeys(deployFile('.env.production.example'));
    $missing = array_diff(array_keys(envKeys((string) file_get_contents(dirname(__DIR__, 2).'/.env.example'))), array_keys($production));

    expect($missing)->toBe([])
        ->and($production['APP_ENV'])->toBe('production')
        ->and($production['APP_DEBUG'])->toBe('false')
        ->and($production['APP_KEY'])->toBe('')
        ->and($production['DB_PASSWORD'])->toBe('')
        ->and($production['APP_URL'])->toBe('https://7bintang-mart.wan-client.com')
        ->and($production['DB_HOST'])->toBe('127.0.0.1')
        ->and($production['DB_PORT'])->toBe('3307')
        ->and($production['QUEUE_CONNECTION'])->toBe('database')
        ->and($production['SESSION_DRIVER'])->toBe('database')
        ->and($production['CACHE_STORE'])->toBe('database')
        ->and($production['SESSION_SECURE_COOKIE'])->toBe('true')
        ->and($production['LOG_LEVEL'])->not->toBe('debug');
});

it('lets an RMS 2 package of the largest allowed size through Nginx and PHP-FPM', function () {
    $nginx = deployFile('nginx/pos-hq.conf');
    $fpm = deployFile('php-fpm/pos-hq.conf');
    preg_match('/client_max_body_size\s+(\S+);/', $nginx, $body);
    preg_match('/upload_max_filesize\]\s*=\s*(\S+)/', $fpm, $upload);
    preg_match('/post_max_size\]\s*=\s*(\S+)/', $fpm, $post);
    $appMb = (int) ceil(Rms2ImportController::MAX_UPLOAD_KB / 1024);

    expect(megabytes($body[1]))->toBeGreaterThan($appMb)
        ->and(megabytes($upload[1]))->toBeGreaterThan($appMb)
        ->and(megabytes($post[1]))->toBe(megabytes($upload[1]))
        ->and(megabytes($body[1]))->toBe(megabytes($post[1]));
});

it('serves the app through its own PHP-FPM pool, HTTPS only', function () {
    $nginx = deployFile('nginx/pos-hq.conf');
    $fpm = deployFile('php-fpm/pos-hq.conf');
    preg_match('/fastcgi_pass unix:(\S+);/', $nginx, $pass);
    preg_match('/^listen = (\S+)$/m', $fpm, $listen);

    expect($pass[1])->toBe($listen[1])
        ->and($fpm)->toMatch('/^user = poshq$/m')->not->toContain('user = www-data')
        ->and($fpm)->toContain('[pos-hq]')
        ->and($nginx)->toContain('root /var/www/pos-hq/src/hq/public;')
        ->and($nginx)->toContain('return 301 https://$host$request_uri;')
        ->and($nginx)->toContain('listen 443 ssl http2;')
        ->and($nginx)->toContain('/etc/letsencrypt/live/7bintang-mart.wan-client.com/fullchain.pem')
        ->and($nginx)->toContain('Strict-Transport-Security')
        ->and($nginx)->toContain('gzip on;');
});

it('runs the queue worker and the scheduler as poshq and restarts them automatically', function (string $unit, string $command) {
    $contents = deployFile("systemd/{$unit}");

    expect($contents)->toContain('User=poshq')
        ->and($contents)->toContain('Restart=always')
        ->and($contents)->toContain('WorkingDirectory=/var/www/pos-hq/src/hq')
        ->and($contents)->toContain("artisan {$command}");
})->with([
    ['pos-hq-queue.service', 'queue:work database'],
    ['pos-hq-scheduler.service', 'schedule:work'],
]);

it('backs up MySQL daily with a consistent dump kept 14 days', function () {
    $script = deployFile('backup-mysql.sh');

    expect($script)->toContain('--single-transaction')
        ->and($script)->toContain('BACKUP_KEEP_DAYS="${BACKUP_KEEP_DAYS:-14}"')
        ->and($script)->toContain('gzip')
        ->and(deployFile('systemd/pos-hq-backup.timer'))->toContain('OnCalendar=')->toContain('Persistent=true')
        ->and(deployFile('systemd/pos-hq-backup.service'))->toContain('ExecStart=/var/www/pos-hq/deploy/hq/backup-mysql.sh');
});

it('deploys in maintenance mode with the production steps in order', function () {
    $script = deployFile('deploy.sh');
    $steps = [
        'git fetch', 'artisan down', 'checkout --force --detach', 'install --no-dev --optimize-autoloader',
        'npm ci', 'npm run build', 'artisan pos:migrate', 'artisan migrate --force', 'artisan pos:setup',
        'artisan config:cache', 'artisan route:cache', 'artisan view:cache', 'artisan queue:restart', 'artisan up',
    ];
    $positions = array_map(fn (string $step) => strrpos($script, $step), $steps);

    expect($positions)->not->toContain(false)
        ->and($positions)->toBe(array_values(array_unique($positions)))
        ->and($positions)->toBe(collect($positions)->sort()->values()->all())
        ->and($script)->toStartWith("#!/usr/bin/env bash\n")
        ->and($script)->toContain('set -Eeuo pipefail');
});

it('waits for mysql84.service, never mysql.service (MariaDB on this server)', function (string $unit) {
    $contents = deployFile("systemd/{$unit}");

    expect($contents)->toMatch('/^After=.*\bmysql84\.service\b/m')
        ->and($contents)->toMatch('/^Wants=.*\bmysql84\.service\b/m')
        ->and($contents)->not->toMatch('/(^|[\s=])mysql\.service/m');
})->with(['pos-hq-queue.service', 'pos-hq-scheduler.service', 'pos-hq-backup.service']);

it('backs up only with the MySQL 8.4 clients, credentials from a 600 .cnf, and checks the server version', function () {
    $script = deployFile('backup-mysql.sh');
    $code = implode("\n", array_filter(explode("\n", $script), fn (string $line) => ! str_starts_with(ltrim($line), '#')));

    expect($script)->toContain('MYSQL_BIN_DIR="${MYSQL_BIN_DIR:-/opt/mysql84/bin}"')
        ->and($script)->toContain('MYSQL_PORT="${MYSQL_PORT:-3307}"')
        ->and($script)->toContain('client_args=(--defaults-file="$BACKUP_MYCNF" --host="$MYSQL_HOST" --port="$MYSQL_PORT"')
        ->and($script)->toContain('"$MYSQLDUMP" "${client_args[@]}"')
        ->and($script)->toContain('SELECT VERSION()')
        ->and($script)->toContain('^8\.4\.[0-9]+')
        ->and($script)->toContain('600')
        // No client from the PATH (MariaDB 10.6 on this server) and no password on the command line.
        ->and($code)->not->toMatch('/(^|[\s|(])(mysql|mysqldump)\s/m')
        ->and($code)->not->toContain('--password')
        ->and($code)->not->toMatch('/\$MYSQL.*\s-p(\s|$)/m');
});

it('documents only the MySQL 8.4 clients on port 3307 and deploys the release tag', function () {
    $doc = (string) file_get_contents(dirname(__DIR__, 4).'/docs/deploy-hq.md');
    preg_match_all('/^```(\w*)\n(.*?)^```/ms', $doc, $blocks, PREG_SET_ORDER);
    $commands = implode("\n", array_map(fn (array $b) => $b[2], array_filter($blocks, fn (array $b) => in_array($b[1], ['bash', 'sh', ''], true))));
    preg_match_all('/(?<![\w\/.-])(?:\/opt\/mysql84\/bin\/)?(mysql|mysqldump)(?=\s)[^\n]*/', $commands, $calls);

    expect($calls[0])->not->toBeEmpty();
    foreach ($calls[0] as $call) {
        expect($call)->toStartWith('/opt/mysql84/bin/');
        if (str_contains($call, '--version')) {
            continue;
        }
        expect($call)
            ->and($call)->toContain('-h 127.0.0.1 -P 3307');
    }
    expect($doc)->toContain('deploy.sh v1.0.0')
        ->and($doc)->toContain('mysql84.service')
        ->and($doc)->not->toContain('deploy.sh master');
});
