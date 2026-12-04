<?php

namespace App\Support\Stock;

use App\Support\Decimal;
use App\Support\MasterData\MasterDataWriter;
use App\Support\Purchasing\PurchaseInvoices;
use Brick\Math\BigDecimal;
use Carbon\CarbonImmutable;
use Illuminate\Pagination\LengthAwarePaginator;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Str;
use Illuminate\Validation\ValidationException;
use stdClass;

/**
 * Stok Opname at HQ: the counts the nodes submitted (copies), with the difference per product and expiry (counted -
 * system at the moment it was counted) and its estimated value at the LAST PURCHASE INVOICE PRICE (base_unit_cost of
 * the newest posted invoice line of the product, not a reversal, not reversed); the average cost (HPP) comes with the
 * accounting task. A "Stok Awal" count (kind OPENING, go-live) is valued at the opening cost imported from RMS 2
 * (opening_costs) instead. HQ decides once (stock_count_approvals, HQ-owned, pulled by that node); the node then adjusts.
 *
 * @phpstan-type CountRow array{id: string, number: string, kind: string, scope: string, submitted_at: ?string, node_code: string, location_code: string,
 *     state: string, submitted_by_name: ?string, line_count: int, diff_count: int}
 */
final class StockCounts
{
    public const WAITING = 'WAITING';

    public const APPROVED = 'APPROVED';

    public const REJECTED = 'REJECTED';

    public const STATE_LABELS = [self::WAITING => 'Menunggu', self::APPROVED => 'Disetujui', self::REJECTED => 'Ditolak'];

    public const OPENING = 'OPENING';

    /** How the difference is valued: the last purchase invoice price, or (Stok Awal) the opening cost from RMS 2. */
    public const COST_LAST_INVOICE = 'LAST_INVOICE';

    public const COST_OPENING = 'OPENING';

    public function __construct(private readonly MasterDataWriter $writer) {}

    /**
     * @param  array{node_id: string, state: string}  $filters
     * @return LengthAwarePaginator<int|string, CountRow>
     */
    public function list(array $filters): LengthAwarePaginator
    {
        $tz = (string) config('pos.display_timezone');
        $page = DB::table('stock_counts as s')
            ->join('nodes as n', 'n.id', '=', 's.node_id')
            ->join('locations as l', 'l.id', '=', 's.location_id')
            ->leftJoin('stock_count_approvals as a', 'a.stock_count_id', '=', 's.id')
            ->leftJoin('users as u', 'u.id', '=', 's.submitted_by')
            ->where('s.status', 'SUBMITTED')
            ->when($filters['node_id'] !== '', fn ($q) => $q->where('s.node_id', $filters['node_id']))
            ->when($filters['state'] === self::WAITING, fn ($q) => $q->whereNull('a.id'))
            ->when(in_array($filters['state'], [self::APPROVED, self::REJECTED], true), fn ($q) => $q->where('a.decision', $filters['state']))
            ->orderByRaw('a.id IS NOT NULL')->orderByDesc('s.submitted_at')
            ->select(['s.id', 's.number', 's.kind', 's.scope', 's.submitted_at', 'n.code as node_code', 'l.code as location_code', 'a.decision',
                'u.full_name as submitted_by_name'])
            ->selectRaw('(SELECT COUNT(*) FROM stock_count_lines x WHERE x.stock_count_id = s.id) AS line_count')
            ->selectRaw('(SELECT COUNT(*) FROM stock_count_lines x WHERE x.stock_count_id = s.id AND x.counted_qty <> x.system_qty) AS diff_count')
            ->paginate(25)->withQueryString();

        return $page->through(fn (stdClass $s): array => [
            'id' => (string) $s->id, 'number' => (string) $s->number, 'kind' => (string) $s->kind, 'scope' => (string) $s->scope,
            'submitted_at' => $s->submitted_at === null ? null : CarbonImmutable::parse((string) $s->submitted_at, 'UTC')->setTimezone($tz)->format('Y-m-d H:i'),
            'node_code' => (string) $s->node_code, 'location_code' => (string) $s->location_code,
            'state' => $s->decision === null ? self::WAITING : (string) $s->decision,
            'submitted_by_name' => $s->submitted_by_name === null ? null : (string) $s->submitted_by_name,
            'line_count' => (int) $s->line_count, 'diff_count' => (int) $s->diff_count,
        ]);
    }

    /**
     * Header, decision and lines with difference and estimated value; $onlyDiff = lines with a difference only.
     *
     * @return array{count: array<string, mixed>, lines: list<array<string, mixed>>, total_value: string, unpriced: int, cost_source: string}
     */
    public function detail(string $id, bool $onlyDiff): array
    {
        $tz = (string) config('pos.display_timezone');
        $count = DB::table('stock_counts as s')
            ->join('nodes as n', 'n.id', '=', 's.node_id')
            ->join('locations as l', 'l.id', '=', 's.location_id')
            ->leftJoin('stock_count_approvals as a', 'a.stock_count_id', '=', 's.id')
            ->leftJoin('users as su', 'su.id', '=', 's.submitted_by')
            ->leftJoin('users as du', 'du.id', '=', 'a.decided_by')
            ->where('s.id', $id)->where('s.status', 'SUBMITTED')
            ->first(['s.id', 's.number', 's.kind', 's.scope', 's.notes', 's.started_at', 's.submitted_at', 'n.code as node_code', 'n.name as node_name',
                'l.code as location_code', 'su.full_name as submitted_by_name', 'a.decision', 'a.notes as decision_notes', 'a.decided_at',
                'du.full_name as decided_by_name']);
        abort_if($count === null, 404);
        $local = fn (?string $utc) => $utc === null ? null : CarbonImmutable::parse($utc, 'UTC')->setTimezone($tz)->format('Y-m-d H:i');

        $rows = DB::table('stock_count_lines as l')
            ->join('products as p', 'p.id', '=', 'l.product_id')
            ->join('units as u', 'u.id', '=', 'p.base_unit_id')
            ->leftJoin('users as cu', 'cu.id', '=', 'l.counted_by')
            ->where('l.stock_count_id', $id)
            ->when($onlyDiff, fn ($q) => $q->whereColumn('l.counted_qty', '<>', 'l.system_qty'))
            ->orderBy('p.name')->orderBy('l.expiry_date')
            ->get(['l.product_id', 'p.sku', 'p.name', 'u.code as base_unit', 'l.expiry_date', 'l.system_qty', 'l.counted_qty', 'l.is_zeroed',
                'l.counted_at', 'cu.full_name as counted_by_name']);
        $products = array_values(array_unique($rows->pluck('product_id')->map(fn ($p) => (string) $p)->all()));
        $costSource = $count->kind === self::OPENING ? self::COST_OPENING : self::COST_LAST_INVOICE;
        $costs = $costSource === self::COST_OPENING ? self::openingCosts($products) : self::lastInvoiceCosts($products);

        $total = BigDecimal::zero();
        $unpriced = 0;
        $lines = [];
        foreach ($rows as $r) {
            $diff = Decimal::of((string) $r->counted_qty)->minus(Decimal::of((string) $r->system_qty));
            $cost = $costs[(string) $r->product_id] ?? null;
            $value = $cost === null ? null : $diff->multipliedBy(Decimal::of($cost));
            if ($value !== null) {
                $total = $total->plus($value);
            } elseif (! $diff->isZero()) {
                $unpriced++;
            }
            $lines[] = [
                'sku' => (string) $r->sku, 'name' => (string) $r->name, 'base_unit' => (string) $r->base_unit,
                'expiry_date' => $r->expiry_date === null ? null : (string) $r->expiry_date,
                'system_qty' => Decimal::toString((string) $r->system_qty), 'counted_qty' => Decimal::toString((string) $r->counted_qty),
                'diff_qty' => Decimal::toString($diff), 'unit_cost' => $cost, 'diff_value' => $value === null ? null : Decimal::toString($value),
                'is_zeroed' => (bool) $r->is_zeroed, 'counted_at' => $local((string) $r->counted_at),
                'counted_by_name' => $r->counted_by_name === null ? null : (string) $r->counted_by_name,
            ];
        }
        $header = (array) $count;
        $header['state'] = $count->decision === null ? self::WAITING : (string) $count->decision;
        foreach (['started_at', 'submitted_at', 'decided_at'] as $time) {
            $header[$time] = $local($header[$time] === null ? null : (string) $header[$time]);
        }

        return ['count' => $header, 'lines' => $lines, 'total_value' => Decimal::toString($total), 'unpriced' => $unpriced, 'cost_source' => $costSource];
    }

    /** Approve or reject once; a rejection needs a note. Pulled by the node, which adjusts on APPROVED. */
    public function decide(string $id, string $decision, ?string $notes, string $userId): void
    {
        if (! in_array($decision, [self::APPROVED, self::REJECTED], true)) {
            throw ValidationException::withMessages(['decision' => 'Keputusan tidak valid.']);
        }
        if ($decision === self::REJECTED && trim((string) $notes) === '') {
            throw ValidationException::withMessages(['notes' => 'Catatan wajib diisi untuk menolak.']);
        }
        DB::transaction(function () use ($id, $decision, $notes, $userId) {
            $count = DB::table('stock_counts')->where('id', $id)->lockForUpdate()->first(['id', 'status']);
            abort_if($count === null || $count->status !== 'SUBMITTED', 404);
            if (DB::table('stock_count_approvals')->where('stock_count_id', $id)->exists()) {
                throw ValidationException::withMessages(['decision' => 'Stok opname ini sudah diputuskan.']);
            }
            $approvalId = Str::uuid7()->toString();
            DB::table('stock_count_approvals')->insert([
                'id' => $approvalId, 'stock_count_id' => $id, 'decision' => $decision,
                'notes' => trim((string) $notes) === '' ? null : trim((string) $notes), 'decided_by' => $userId,
                'decided_at' => CarbonImmutable::now('UTC')->format('Y-m-d H:i:s.v'), 'version' => $this->writer->takeVersion(),
            ]);
            $this->writer->auditDocument('stock_count_approvals', $approvalId, $decision === self::APPROVED ? 'APPROVE' : 'REJECT', null,
                (array) DB::table('stock_count_approvals')->where('id', $approvalId)->first());
        });
    }

    /**
     * The opening cost per base unit imported from RMS 2 (opening_costs), for valuing a Stok Awal count.
     *
     * @param  list<string>  $products
     * @return array<string, string>
     */
    public static function openingCosts(array $products): array
    {
        if ($products === []) {
            return [];
        }
        $costs = [];
        foreach (DB::table('opening_costs')->whereIn('product_id', $products)->get(['product_id', 'base_unit_cost']) as $r) {
            $costs[(string) $r->product_id] = Decimal::toString((string) $r->base_unit_cost);
        }

        return $costs;
    }

    /**
     * The newest posted purchase invoice cost per base unit of each product (not a reversal, not reversed).
     *
     * @param  list<string>  $products
     * @return array<string, string>
     */
    public static function lastInvoiceCosts(array $products): array
    {
        if ($products === []) {
            return [];
        }
        $rows = DB::table('purchase_invoice_lines as l')
            ->join('purchase_invoices as i', 'i.id', '=', 'l.purchase_invoice_id')
            ->whereIn('l.product_id', $products)->where('i.status', PurchaseInvoices::POSTED)->whereNull('i.reverses_id')
            ->whereNotExists(fn ($q) => $q->from('purchase_invoices as r')->whereColumn('r.reverses_id', 'i.id'))
            ->orderByDesc('i.posted_at')->orderByDesc('i.id')
            ->get(['l.product_id', 'l.base_unit_cost']);
        $costs = [];
        foreach ($rows as $r) {
            $costs[(string) $r->product_id] ??= Decimal::toString((string) $r->base_unit_cost);
        }

        return $costs;
    }
}
