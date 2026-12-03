<?php

namespace App\Support\Stock;

use Carbon\CarbonImmutable;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Log;
use Throwable;

/**
 * HQ's stock_balances compared with SUM(stock_ledger) per location, product and expiry bucket — the node's nightly
 * check, run at HQ (daily and from the dashboard). Never repairs: differences are logged and shown; a person decides
 * and runs php artisan pos:stock-rebuild. Every run is kept in stock_integrity_runs.
 */
final class StockIntegrity
{
    public const SCHEDULE = 'SCHEDULE';

    public const MANUAL = 'MANUAL';

    public const MAX_LISTED = 100;

    /** @return array{id: int, mismatch_count: int, balance_rows: int, error: ?string} */
    public function check(string $trigger): array
    {
        $now = CarbonImmutable::now('UTC')->format('Y-m-d H:i:s.v');
        try {
            $mismatches = array_map(fn (object $r) => (array) $r, DB::select(
                "SELECT x.location_id, l.code AS location_code, n.code AS node_code, x.product_id, p.sku, x.expiry_key,
                        SUM(x.balance_qty) AS balance_qty, SUM(x.ledger_qty) AS ledger_qty
                 FROM (
                     SELECT location_id, product_id, expiry_key, base_qty AS balance_qty, 0 AS ledger_qty FROM stock_balances
                     UNION ALL
                     SELECT location_id, product_id, COALESCE(expiry_date, DATE '9999-12-31'), 0, base_qty FROM stock_ledger
                 ) x
                 LEFT JOIN locations l ON l.id = x.location_id
                 LEFT JOIN nodes n ON n.id = l.node_id
                 LEFT JOIN products p ON p.id = x.product_id
                 GROUP BY x.location_id, l.code, n.code, x.product_id, p.sku, x.expiry_key
                 HAVING SUM(x.balance_qty) <> SUM(x.ledger_qty)
                 ORDER BY n.code, l.code, p.sku, x.expiry_key"
            ));
            $balanceRows = DB::table('stock_balances')->count();
            $id = DB::table('stock_integrity_runs')->insertGetId([
                'checked_at' => $now, 'trigger_source' => $trigger, 'balance_rows' => $balanceRows,
                'mismatch_count' => count($mismatches),
                'mismatches' => json_encode(array_slice($mismatches, 0, self::MAX_LISTED), JSON_THROW_ON_ERROR),
            ]);
            if ($mismatches !== []) {
                Log::warning('Stock integrity: '.count($mismatches).' bucket(s) where stock_balances differs from SUM(stock_ledger).',
                    ['run' => $id, 'first' => array_slice($mismatches, 0, 5)]);
            }

            return ['id' => $id, 'mismatch_count' => count($mismatches), 'balance_rows' => $balanceRows, 'error' => null];
        } catch (Throwable $e) {
            Log::error('Stock integrity check failed: '.$e->getMessage());
            $id = DB::table('stock_integrity_runs')->insertGetId([
                'checked_at' => $now, 'trigger_source' => $trigger, 'error' => $e->getMessage(),
            ]);

            return ['id' => $id, 'mismatch_count' => 0, 'balance_rows' => 0, 'error' => $e->getMessage()];
        }
    }

    /** @return array{checked_at: string, trigger_source: string, balance_rows: int, mismatch_count: int, error: ?string, mismatches: list<array<string, mixed>>}|null */
    public function latest(): ?array
    {
        $row = DB::table('stock_integrity_runs')->orderByDesc('id')->first();
        if ($row === null) {
            return null;
        }
        $r = (array) $row;
        $list = json_decode((string) ($r['mismatches'] ?? '[]'), true);

        return [
            'checked_at' => CarbonImmutable::parse((string) $r['checked_at'], 'UTC')->setTimezone((string) config('pos.display_timezone'))->format('d/m/Y H:i'),
            'trigger_source' => (string) $r['trigger_source'],
            'balance_rows' => (int) $r['balance_rows'],
            'mismatch_count' => (int) $r['mismatch_count'],
            'error' => $r['error'] === null ? null : (string) $r['error'],
            'mismatches' => is_array($list) ? array_values(array_slice($list, 0, 20)) : [],
        ];
    }
}
