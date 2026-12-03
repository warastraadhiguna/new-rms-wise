<?php

namespace App\Http\Controllers;

use App\Support\Stock\StockCounts;
use Illuminate\Http\RedirectResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Gate;
use Inertia\Inertia;
use Inertia\Response;

/** Stok -> Stok Opname (stock.view or stock.count.approve to read; stock.count.approve to decide). */
class StockCountController extends Controller
{
    public function index(Request $request, StockCounts $counts): Response
    {
        $filters = ['node_id' => (string) $request->query('node_id', ''), 'state' => (string) $request->query('state', '')];

        return Inertia::render('stock/counts', [
            'filters' => $filters,
            'counts' => $counts->list($filters),
            'states' => StockCounts::STATE_LABELS,
            'nodes' => DB::table('nodes')->whereNull('deleted_at')->where('type', '!=', 'HQ')->orderBy('code')->get(['id', 'code', 'name']),
        ]);
    }

    public function show(Request $request, string $id, StockCounts $counts): Response
    {
        $onlyDiff = $request->boolean('selisih');

        return Inertia::render('stock/count', $counts->detail($id, $onlyDiff) + [
            'onlyDiff' => $onlyDiff,
            'states' => StockCounts::STATE_LABELS,
            'canDecide' => Gate::allows('stock.count.approve'),
        ]);
    }

    public function decide(Request $request, string $id, StockCounts $counts): RedirectResponse
    {
        $data = $request->validate(['decision' => ['required', 'string'], 'notes' => ['nullable', 'string', 'max:2000']]);
        $counts->decide($id, (string) $data['decision'], isset($data['notes']) ? (string) $data['notes'] : null,
            (string) $request->user()?->getAuthIdentifier());

        return $this->saved($data['decision'] === StockCounts::APPROVED
            ? 'Stok opname disetujui; node akan membuat penyesuaian stok.'
            : 'Stok opname ditolak.');
    }
}
