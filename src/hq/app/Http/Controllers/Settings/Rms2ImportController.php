<?php

namespace App\Http\Controllers\Settings;

use App\Http\Controllers\Controller;
use App\Support\MasterData\WriteContext;
use App\Support\Rms2\Rms2Imports;
use Carbon\CarbonImmutable;
use Illuminate\Http\RedirectResponse;
use Illuminate\Http\Request;
use Illuminate\Http\UploadedFile;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\ValidationException;
use Inertia\Inertia;
use Inertia\Response;
use InvalidArgumentException;
use stdClass;

/** Pengaturan -> Import RMS 2 (settings.manage and master.edit): upload, dry run report, then import. */
class Rms2ImportController extends Controller
{
    private const URL = '/pengaturan/import-rms2';

    /** Largest RMS 2 package (KB). deploy/hq: Nginx client_max_body_size and PHP-FPM upload limits are above it. */
    public const MAX_UPLOAD_KB = 51200;

    public function index(Request $request): Response
    {
        $tz = (string) config('pos.display_timezone');
        $local = fn (?string $utc) => $utc === null ? null : CarbonImmutable::parse($utc, 'UTC')->setTimezone($tz)->format('Y-m-d H:i');
        $runs = DB::table('import_runs as r')->leftJoin('users as u', 'u.id', '=', 'r.created_by')
            ->orderByDesc('r.id')->limit(20)
            ->get(['r.id', 'r.file_name', 'r.status', 'r.created_at', 'r.imported_at', 'r.exported_at', 'u.full_name'])
            ->map(fn (stdClass $r) => ['id' => (int) $r->id, 'file_name' => (string) $r->file_name, 'status' => (string) $r->status,
                'created_at' => $local((string) $r->created_at), 'imported_at' => $local($r->imported_at === null ? null : (string) $r->imported_at),
                'exported_at' => $local($r->exported_at === null ? null : (string) $r->exported_at), 'created_by_name' => $r->full_name])->all();
        $selected = $request->integer('run') ?: ($runs[0]['id'] ?? null);
        $run = $selected === null ? null : DB::table('import_runs')->where('id', $selected)->first(['id', 'file_name', 'status', 'report']);

        return Inertia::render('settings/import-rms2', [
            'runs' => $runs,
            'run' => $run === null ? null : ['id' => (int) $run->id, 'file_name' => (string) $run->file_name, 'status' => (string) $run->status,
                'report' => json_decode((string) $run->report, true)],
        ]);
    }

    public function upload(Request $request, Rms2Imports $imports): RedirectResponse
    {
        $request->validate(['package' => ['required', 'file', 'max:'.self::MAX_UPLOAD_KB]], ['package.required' => 'Pilih file paket RMS 2 (.zip).']);
        $file = $request->file('package');
        abort_unless($file instanceof UploadedFile, 422);
        try {
            $id = $imports->dryRun((string) $file->getRealPath(), $file->getClientOriginalName(), WriteContext::fromRequest());
        } catch (InvalidArgumentException $e) {
            throw ValidationException::withMessages(['package' => $e->getMessage()]);
        }

        return $this->saved('Dry run selesai: periksa laporan sebelum mengimpor.', self::URL.'?run='.$id);
    }

    public function import(int $id, Rms2Imports $imports): RedirectResponse
    {
        try {
            $imports->import($id, WriteContext::fromRequest());
        } catch (InvalidArgumentException $e) {
            throw ValidationException::withMessages(['import' => $e->getMessage()]);
        }

        return $this->saved('Data RMS 2 diimpor.', self::URL.'?run='.$id);
    }
}
