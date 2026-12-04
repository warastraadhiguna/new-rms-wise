<?php

namespace App\Console\Commands;

use App\Support\MasterData\WriteContext;
use App\Support\Rms2\Rms2Imports;
use Illuminate\Console\Command;
use Illuminate\Support\Facades\DB;
use InvalidArgumentException;

/** php artisan pos:import-rms2 rms2.zip [--yes]: dry run report first, then the import (asked, or --yes). */
class PosImportRms2 extends Command
{
    protected $signature = 'pos:import-rms2 {path : Paket dari Pos.Rms2Export (.zip)} {--yes : Langsung impor setelah dry run}';

    protected $description = 'Impor master data RMS 2 (dry run dulu, lalu impor setelah dikonfirmasi).';

    public function handle(Rms2Imports $imports): int
    {
        $path = (string) $this->argument('path');
        if (! is_file($path)) {
            $this->error("File tidak ditemukan: {$path}");

            return self::FAILURE;
        }
        try {
            $run = $imports->dryRun($path, basename($path), WriteContext::system());
        } catch (InvalidArgumentException $e) {
            $this->error($e->getMessage());

            return self::FAILURE;
        }
        $this->report(json_decode((string) DB::table('import_runs')->where('id', $run)->value('report'), true), 'DRY RUN');
        if (! $this->option('yes') && ! $this->confirm('Impor sekarang?', false)) {
            $this->info("Tidak diimpor. Dry run tersimpan (import_runs #{$run}).");

            return self::SUCCESS;
        }
        $this->report($imports->import($run, WriteContext::system()), 'IMPOR');

        return self::SUCCESS;
    }

    /** @param array<string, mixed> $report */
    private function report(array $report, string $title): void
    {
        $this->info($title);
        $rows = [];
        foreach ($report['counts'] ?? [] as $entity => $c) {
            $rows[] = [$entity, $c['create'], $c['update'], $c['unchanged'], $c['skip']];
        }
        $this->table(['Data', 'Baru', 'Diubah', 'Tetap', 'Dilewati'], $rows);
        foreach ($report['problems'] ?? [] as $p) {
            $this->line("  ! [{$p['entity']}] {$p['code']}: {$p['message']}");
        }
        foreach ($report['discounts'] ?? [] as $d) {
            $this->line("  % diskon {$d['kind']} {$d['code']} {$d['name']}: {$d['pct']}% (tidak diimpor)");
        }
        foreach ($report['notes'] ?? [] as $n) {
            $this->line("  - {$n}");
        }
    }
}
