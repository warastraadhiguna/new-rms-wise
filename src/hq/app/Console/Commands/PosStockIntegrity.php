<?php

namespace App\Console\Commands;

use App\Support\Stock\StockIntegrity;
use Illuminate\Console\Command;

/** Compares HQ's stock_balances with SUM(stock_ledger); scheduled daily (routes/console.php). Never repairs. */
class PosStockIntegrity extends Command
{
    protected $signature = 'pos:stock-integrity';

    protected $description = 'Check HQ stock balances against the stock ledger copies (logged and shown on the dashboard)';

    public function handle(StockIntegrity $integrity): int
    {
        $result = $integrity->check(StockIntegrity::SCHEDULE);
        if ($result['error'] !== null) {
            $this->components->error('Check failed: '.$result['error']);

            return self::FAILURE;
        }
        $result['mismatch_count'] === 0
            ? $this->components->info("Stock balances match the ledger ({$result['balance_rows']} buckets).")
            : $this->components->warn("{$result['mismatch_count']} bucket(s) differ from the ledger; see the dashboard. Repair: php artisan pos:stock-rebuild");

        return $result['mismatch_count'] === 0 ? self::SUCCESS : self::FAILURE;
    }
}
