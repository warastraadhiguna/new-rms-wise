<?php

namespace App\Http\Controllers;

use App\Sync\SyncRejections;
use Carbon\CarbonImmutable;
use Illuminate\Http\RedirectResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\ValidationException;
use Inertia\Inertia;
use Inertia\Response;

/** Dokumen Gagal Sinkron (permission sync.manage): documents HQ refused for good; never deleted, only marked handled. */
class SyncRejectionController extends Controller
{
    public function index(Request $request): Response
    {
        $status = (string) $request->query('status', 'open');
        $nodeId = (string) $request->query('node_id', '');
        $tz = (string) config('pos.display_timezone');

        $items = DB::table('sync_rejections as r')->join('nodes as n', 'n.id', '=', 'r.node_id')
            ->leftJoin('users as u', 'u.id', '=', 'r.resolved_by')
            ->when($status === 'open', fn ($q) => $q->whereNull('r.resolved_at'))
            ->when($status === 'resolved', fn ($q) => $q->whereNotNull('r.resolved_at'))
            ->when($nodeId !== '', fn ($q) => $q->where('r.node_id', $nodeId))
            ->orderByDesc('r.last_rejected_at')
            ->select(['r.id', 'n.code as node_code', 'n.name as node_name', 'r.doc_type', 'r.doc_id', 'r.doc_number', 'r.code',
                'r.message', 'r.attempts', 'r.last_rejected_at', 'r.resolution', 'r.resolved_at', 'u.full_name as resolved_by_name'])
            ->paginate(50)->withQueryString()
            ->through(function (object $row) use ($tz) {
                $r = (array) $row;
                $r['last_rejected_at'] = CarbonImmutable::parse((string) $r['last_rejected_at'], 'UTC')->setTimezone($tz)->format('d/m/Y H:i');
                $r['resolved_at'] = $r['resolved_at'] === null ? null
                    : CarbonImmutable::parse((string) $r['resolved_at'], 'UTC')->setTimezone($tz)->format('d/m/Y H:i');

                return $r;
            });

        return Inertia::render('sync/rejections', [
            'filters' => ['status' => $status, 'node_id' => $nodeId],
            'items' => $items,
            'nodes' => DB::table('nodes')->whereNull('deleted_at')->where('type', '!=', 'HQ')->orderBy('code')->get(['id', 'code', 'name']),
        ]);
    }

    public function show(int $id): Response
    {
        $row = DB::table('sync_rejections as r')->join('nodes as n', 'n.id', '=', 'r.node_id')
            ->leftJoin('users as u', 'u.id', '=', 'r.resolved_by')->where('r.id', $id)
            ->first(['r.*', 'n.code as node_code', 'n.name as node_name', 'u.full_name as resolved_by_name']);
        abort_unless($row !== null, 404);
        $r = (array) $row;
        $decoded = json_decode((string) $r['payload'], true);
        $r['payload'] = json_encode($decoded, JSON_PRETTY_PRINT | JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);

        return Inertia::render('sync/rejection', ['rejection' => $r]);
    }

    public function resolve(Request $request, int $id, SyncRejections $rejections): RedirectResponse
    {
        $data = $request->validate(['note' => ['required', 'string', 'min:5', 'max:2000']],
            ['note.required' => 'Catatan wajib diisi.', 'note.min' => 'Catatan minimal 5 karakter.']);
        abort_unless(DB::table('sync_rejections')->where('id', $id)->exists(), 404);
        if (! $rejections->resolve($id, (string) $request->user()?->getAuthIdentifier(), trim((string) $data['note']))) {
            throw ValidationException::withMessages(['note' => 'Dokumen ini sudah ditangani.']);
        }

        return $this->saved('Dokumen ditandai sudah ditangani.');
    }
}
