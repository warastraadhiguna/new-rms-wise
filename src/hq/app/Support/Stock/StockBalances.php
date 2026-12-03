<?php

namespace App\Support\Stock;

use App\Support\Decimal;
use Illuminate\Support\Facades\DB;

/**
 * HQ's stock_balances: a cache of the stock_ledger copies the nodes push, kept like at the node (one row per location,
 * product and expiry bucket, 9999-12-31 = no expiry, base unit) and updated in the same transaction that stores the
 * ledger rows. Rows are added in key order so two documents touching the same buckets never deadlock each other.
 */
final class StockBalances
{
    public const NO_EXPIRY = '9999-12-31';

    /** @param  list<array<string, mixed>>  $ledgerRows  new stock_ledger rows (location_id, product_id, expiry_date, base_qty) */
    public static function add(array $ledgerRows): void
    {
        $buckets = [];
        foreach ($ledgerRows as $row) {
            $expiry = isset($row['expiry_date']) && $row['expiry_date'] !== '' ? substr((string) $row['expiry_date'], 0, 10) : self::NO_EXPIRY;
            $key = $row['location_id'].'|'.$row['product_id'].'|'.$expiry;
            $buckets[$key] = Decimal::add($buckets[$key] ?? '0', Decimal::toString((string) $row['base_qty']));
        }
        ksort($buckets, SORT_STRING);

        foreach ($buckets as $key => $qty) {
            [$location, $product, $expiry] = explode('|', $key);
            DB::statement(
                'INSERT INTO stock_balances (location_id, product_id, expiry_key, base_qty) VALUES (?, ?, ?, ?) AS new
                 ON DUPLICATE KEY UPDATE base_qty = stock_balances.base_qty + new.base_qty',
                [$location, $product, $expiry, Decimal::toString($qty)],
            );
        }
    }

    /**
     * Recomputes every balance from the ledger (php artisan pos:stock-rebuild): for copies stored before HQ kept
     * balances, or after an integrity check found differences. Returns the number of buckets written.
     */
    public static function rebuild(): int
    {
        return DB::transaction(function () {
            DB::table('stock_balances')->lockForUpdate()->update(['base_qty' => 0]);
            DB::statement(
                "INSERT INTO stock_balances (location_id, product_id, expiry_key, base_qty)
                 SELECT * FROM (
                     SELECT location_id, product_id, COALESCE(expiry_date, DATE '9999-12-31') AS expiry_key, SUM(base_qty) AS qty
                     FROM stock_ledger GROUP BY location_id, product_id, COALESCE(expiry_date, DATE '9999-12-31')
                 ) AS new
                 ON DUPLICATE KEY UPDATE base_qty = new.qty"
            );

            return DB::table('stock_balances')->count();
        });
    }
}
