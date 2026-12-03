<?php

namespace App\Http\Controllers;

use App\Support\Decimal;
use Carbon\CarbonImmutable;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;
use Inertia\Inertia;
use Inertia\Response;
use stdClass;

/**
 * Stok -> Penyesuaian (stock.view): every stock adjustment the nodes pushed (manual and from approved stock counts) per
 * node, reason and period (display timezone days), with their lines, for supervision.
 */
class StockAdjustmentController extends Controller
{
    public function index(Request $request): Response
    {
        $tz = (string) config('pos.display_timezone');
        $today = CarbonImmutable::now($tz);
        $isDate = fn (string $v) => (bool) preg_match('/^\d{4}-\d{2}-\d{2}$/', $v);
        $filters = [
            'node_id' => (string) $request->query('node_id', ''),
            'reason_id' => (string) $request->query('reason_id', ''),
            'from' => $isDate((string) $request->query('from', '')) ? (string) $request->query('from') : $today->startOfMonth()->format('Y-m-d'),
            'to' => $isDate((string) $request->query('to', '')) ? (string) $request->query('to') : $today->format('Y-m-d'),
        ];
        $fromUtc = CarbonImmutable::createFromFormat('!Y-m-d', $filters['from'], $tz)?->utc()->format('Y-m-d H:i:s.v');
        $toUtc = CarbonImmutable::createFromFormat('!Y-m-d', $filters['to'], $tz)?->addDay()->utc()->format('Y-m-d H:i:s.v');

        $page = DB::table('stock_adjustments as a')
            ->join('nodes as n', 'n.id', '=', 'a.node_id')
            ->join('locations as l', 'l.id', '=', 'a.location_id')
            ->join('reasons as r', 'r.id', '=', 'a.reason_id')
            ->leftJoin('users as u', 'u.id', '=', 'a.created_by')
            ->leftJoin('users as au', 'au.id', '=', 'a.approved_by')
            ->leftJoin('stock_counts as s', 's.id', '=', 'a.stock_count_id')
            ->when($filters['node_id'] !== '', fn ($q) => $q->where('a.node_id', $filters['node_id']))
            ->when($filters['reason_id'] !== '', fn ($q) => $q->where('a.reason_id', $filters['reason_id']))
            ->where('a.adjusted_at', '>=', $fromUtc)->where('a.adjusted_at', '<', $toUtc)
            ->orderByDesc('a.adjusted_at')
            ->paginate(25, ['a.id', 'a.number', 'a.adjusted_at', 'a.notes', 'n.code as node_code', 'l.code as location_code', 'r.name as reason_name',
                'u.full_name as created_by_name', 'au.full_name as approved_by_name', 's.number as stock_count_number'])
            ->withQueryString();
        $lines = DB::table('stock_adjustment_lines as x')->join('products as p', 'p.id', '=', 'x.product_id')
            ->join('units as bu', 'bu.id', '=', 'p.base_unit_id')
            ->whereIn('x.stock_adjustment_id', collect($page->items())->pluck('id'))
            ->orderBy('p.name')
            ->get(['x.stock_adjustment_id', 'p.sku', 'p.name', 'bu.code as base_unit', 'x.expiry_date', 'x.base_qty'])
            ->groupBy('stock_adjustment_id');

        return Inertia::render('stock/adjustments', [
            'filters' => $filters,
            'adjustments' => $page->through(fn (stdClass $a): array => [
                'id' => (string) $a->id, 'number' => (string) $a->number,
                'adjusted_at' => CarbonImmutable::parse((string) $a->adjusted_at, 'UTC')->setTimezone($tz)->format('Y-m-d H:i'),
                'notes' => $a->notes === null ? null : (string) $a->notes, 'node_code' => (string) $a->node_code,
                'location_code' => (string) $a->location_code, 'reason_name' => (string) $a->reason_name,
                'created_by_name' => $a->created_by_name === null ? null : (string) $a->created_by_name,
                'approved_by_name' => $a->approved_by_name === null ? null : (string) $a->approved_by_name,
                'stock_count_number' => $a->stock_count_number === null ? null : (string) $a->stock_count_number,
                'lines' => array_values(($lines[$a->id] ?? collect())->map(fn (stdClass $l) => [
                    'sku' => (string) $l->sku, 'name' => (string) $l->name, 'base_unit' => (string) $l->base_unit,
                    'expiry_date' => $l->expiry_date === null ? null : (string) $l->expiry_date, 'base_qty' => Decimal::toString((string) $l->base_qty),
                ])->all()),
            ]),
            'nodes' => DB::table('nodes')->whereNull('deleted_at')->where('type', '!=', 'HQ')->orderBy('code')->get(['id', 'code', 'name']),
            'reasons' => DB::table('reasons')->where('type', 'ADJUSTMENT')->whereNull('deleted_at')->orderBy('name')->get(['id', 'name']),
        ]);
    }
}
