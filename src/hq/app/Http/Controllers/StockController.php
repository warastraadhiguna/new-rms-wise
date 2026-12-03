<?php

namespace App\Http\Controllers;

use App\Support\Stock\StockIntegrity;
use App\Support\Stock\StockQuery;
use Carbon\CarbonImmutable;
use Illuminate\Http\RedirectResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;
use Inertia\Inertia;
use Inertia\Response;

/** Stok (permission stock.view): stock per node per product and the Kartu Stok, from the copies the nodes pushed. */
class StockController extends Controller
{
    public function index(Request $request, StockQuery $stock): Response
    {
        $filters = [
            'node_id' => (string) $request->query('node_id', ''),
            'category_id' => (string) $request->query('category_id', ''),
            'q' => trim((string) $request->query('q', '')),
        ];

        return Inertia::render('stock/index', [
            'filters' => $filters,
            'items' => $stock->totals($filters),
            'nodes' => DB::table('nodes')->whereNull('deleted_at')->where('type', '!=', 'HQ')->orderBy('code')->get(['id', 'code', 'name']),
            'categories' => DB::table('categories')->whereNull('deleted_at')->orderBy('name')->get(['id', 'name']),
        ]);
    }

    public function card(Request $request, StockQuery $stock): Response
    {
        $today = CarbonImmutable::now((string) config('pos.display_timezone'));
        $data = $request->validate([
            'product' => ['required', 'string', 'size:36'],
            'node' => ['required', 'string', 'size:36'],
            'from' => ['nullable', 'date_format:Y-m-d'],
            'to' => ['nullable', 'date_format:Y-m-d', 'after_or_equal:from'],
            'location' => ['nullable', 'string', 'size:36'],
            'page' => ['nullable', 'integer', 'min:1'],
        ]);
        $from = (string) ($data['from'] ?? $today->startOfMonth()->format('Y-m-d'));
        $to = (string) ($data['to'] ?? $today->format('Y-m-d'));
        $card = $stock->card((string) $data['product'], (string) $data['node'], $from, $to,
            ($data['location'] ?? '') === '' ? null : (string) $data['location'], (int) ($data['page'] ?? 1));
        abort_unless($card !== null, 404);

        return Inertia::render('stock/card', [
            'card' => $card,
            'locations' => DB::table('locations')->where('node_id', $data['node'])->whereNull('deleted_at')->orderBy('code')->get(['id', 'code', 'name']),
        ]);
    }

    public function check(StockIntegrity $integrity): RedirectResponse
    {
        $result = $integrity->check(StockIntegrity::MANUAL);

        return $this->saved($result['error'] !== null
            ? 'Pemeriksaan gagal: '.$result['error']
            : ($result['mismatch_count'] === 0 ? 'Saldo stok sesuai kartu stok.' : "{$result['mismatch_count']} saldo berbeda dari kartu stok."));
    }
}
