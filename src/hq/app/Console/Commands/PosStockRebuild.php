<?php

namespace App\Console\Commands;

use App\Support\Stock\StockBalances;
use App\Support\Stock\StockIntegrity;
use Illuminate\Console\Command;

/**
 * Recomputes HQ's stock_balances from the stock_ledger copies — once after upgrading (copies pushed before HQ kept
 * balances) or after the integrity check found differences. The ledger is never changed.
 */
class PosStockRebuild extends Command
{
    protected $signature = 'pos:stock-rebuild';

    protected $description = 'Recompute HQ stock balances from the stock ledger copies';

    public function handle(StockIntegrity $integrity): int
    {
        $buckets = StockBalances::rebuild();
        $check = $integrity->check(StockIntegrity::MANUAL);
        $this->components->info("Stock balances rebuilt: {$buckets} buckets; differences now: {$check['mismatch_count']}.");

        return $check['mismatch_count'] === 0 && $check['error'] === null ? self::SUCCESS : self::FAILURE;
    }
}
