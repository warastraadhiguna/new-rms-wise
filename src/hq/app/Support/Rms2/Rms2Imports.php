<?php

namespace App\Support\Rms2;

use App\Support\MasterData\WriteContext;
use Carbon\CarbonImmutable;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Storage;
use InvalidArgumentException;

/**
 * An uploaded RMS 2 package: stored once (storage/app/rms2/{sha256}.zip), dry run first (import_runs DRY_RUN with its
 * report), imported only on confirmation (status IMPORTED, the import's own report). Shared by the web page and
 * php artisan pos:import-rms2.
 */
final class Rms2Imports
{
    public function __construct(private readonly Rms2Importer $importer) {}

    /** Stores the package and dry-runs it: the import_runs id. */
    public function dryRun(string $path, string $fileName, WriteContext $context): int
    {
        $package = Rms2Package::open($path);
        $stored = 'rms2/'.$package->sha256.'.zip';
        Storage::disk('local')->put($stored, (string) file_get_contents($path));
        $report = $this->importer->run($package, true, $context);

        return (int) DB::table('import_runs')->insertGetId([
            'source' => Rms2Importer::SOURCE, 'file_name' => mb_substr($fileName, 0, 255), 'file_sha256' => $package->sha256,
            'stored_path' => $stored, 'exported_at' => $this->time($package->exportedAt()), 'report' => json_encode($report, JSON_THROW_ON_ERROR),
            'status' => 'DRY_RUN', 'created_by' => $context->userId,
        ]);
    }

    /**
     * Imports a dry-run package for real (its stored file, unchanged since the dry run).
     *
     * @return array<string, mixed> the import report
     */
    public function import(int $runId, WriteContext $context): array
    {
        $run = DB::table('import_runs')->where('id', $runId)->first();
        if ($run === null || $run->status !== 'DRY_RUN') {
            throw new InvalidArgumentException('Paket ini tidak menunggu impor (sudah diimpor atau tidak ada).');
        }
        $path = Storage::disk('local')->path((string) $run->stored_path);
        $package = Rms2Package::open($path);
        if ($package->sha256 !== $run->file_sha256) {
            throw new InvalidArgumentException('File paket berubah sejak dry run; unggah ulang.');
        }
        $report = $this->importer->run($package, false, $context);
        DB::table('import_runs')->where('id', $runId)->update([
            'status' => 'IMPORTED', 'report' => json_encode($report, JSON_THROW_ON_ERROR), 'imported_by' => $context->userId,
            'imported_at' => CarbonImmutable::now('UTC')->format('Y-m-d H:i:s.v'),
        ]);

        return $report;
    }

    private function time(?string $iso): ?string
    {
        return $iso === null ? null : CarbonImmutable::parse($iso)->utc()->format('Y-m-d H:i:s.v');
    }
}
