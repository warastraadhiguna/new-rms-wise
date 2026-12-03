<?php

namespace App\Support\Stock;

use App\Support\Decimal;
use Carbon\CarbonImmutable;
use Illuminate\Contracts\Pagination\LengthAwarePaginator;
use Illuminate\Support\Facades\DB;

/**
 * The HQ "Stok" pages, from HQ's stock_balances (kept from the pushed ledger copies) and stock_ledger copies:
 * stock per node per product in the cashier's mixed format, and the Kartu Stok with a running balance computed like
 * the node's (StockCardService): opening = ledger before the first day, running SUM over the whole range before paging.
 *
 * @phpstan-type StockRow array{node_id: string, node_code: string, node_name: string, product_id: string, sku: string, name: string, category: string|null, base_unit: string, base_qty: string, stock_text: string}
 */
final class StockQuery
{
    public const CARD_PAGE = 500;

    /**
     * @param  array{node_id: string, category_id: string, q: string}  $filters
     * @return LengthAwarePaginator<int|string, StockRow>
     */
    public function totals(array $filters, int $perPage = 50): LengthAwarePaginator
    {
        $q = trim($filters['q']);
        $page = DB::table('stock_balances as sb')
            ->join('locations as l', 'l.id', '=', 'sb.location_id')
            ->join('nodes as n', 'n.id', '=', 'l.node_id')
            ->join('products as p', 'p.id', '=', 'sb.product_id')
            ->join('units as bu', 'bu.id', '=', 'p.base_unit_id')
            ->leftJoin('categories as c', 'c.id', '=', 'p.category_id')
            ->when($filters['node_id'] !== '', fn ($w) => $w->where('n.id', $filters['node_id']))
            ->when($filters['category_id'] !== '', fn ($w) => $w->where(fn ($x) => $x->where('p.category_id', $filters['category_id'])
                ->orWhere('c.parent_id', $filters['category_id'])))
            ->when($q !== '', fn ($w) => $w->where(fn ($x) => $x->where('p.sku', $q)->orWhere('p.name', 'like', "%{$q}%")
                ->orWhereExists(fn ($e) => $e->from('product_barcodes as b')->join('product_units as pu', 'pu.id', '=', 'b.product_unit_id')
                    ->whereColumn('pu.product_id', 'p.id')->where('b.barcode', $q)->whereNull('b.deleted_at'))))
            ->groupBy('n.id', 'n.code', 'n.name', 'p.id', 'p.sku', 'p.name', 'bu.code', 'bu.allow_decimal', 'c.name')
            ->orderBy('n.code')->orderBy('p.name')
            ->select(['n.id as node_id', 'n.code as node_code', 'n.name as node_name', 'p.id as product_id', 'p.sku', 'p.name',
                'bu.code as base_unit', 'bu.allow_decimal', 'c.name as category'])
            ->selectRaw('SUM(sb.base_qty) AS base_qty')
            ->paginate($perPage)
            ->withQueryString();

        $largest = $this->largestUnits(array_values(collect($page->items())->pluck('product_id')->map(fn (mixed $v) => (string) $v)->unique()->all()));

        return $page->through(function (object $row) use ($largest): array {
            $r = (array) $row;
            $product = (string) $r['product_id'];
            [$unit, $conversion] = $largest[$product] ?? [(string) $r['base_unit'], '1'];
            $qty = Decimal::toString((string) $r['base_qty']);

            return [
                'node_id' => (string) $r['node_id'], 'node_code' => (string) $r['node_code'], 'node_name' => (string) $r['node_name'],
                'product_id' => $product, 'sku' => (string) $r['sku'], 'name' => (string) $r['name'],
                'category' => $r['category'] === null ? null : (string) $r['category'], 'base_unit' => (string) $r['base_unit'],
                'base_qty' => $qty,
                'stock_text' => StockDisplay::format($qty, $unit, $conversion, (string) $r['base_unit'], (bool) $r['allow_decimal']),
            ];
        });
    }

    /**
     * Kartu Stok of one product at one node (all its locations, or one), branch dates $from..$to inclusive.
     *
     * @return array<string, mixed>|null null when the product or node does not exist
     */
    public function card(string $productId, string $nodeId, string $from, string $to, ?string $locationId, int $page): ?array
    {
        $product = DB::table('products as p')->join('units as bu', 'bu.id', '=', 'p.base_unit_id')->where('p.id', $productId)
            ->first(['p.id', 'p.sku', 'p.name', 'bu.code as base_unit', 'bu.allow_decimal']);
        $node = DB::table('nodes as n')->join('branches as b', 'b.id', '=', 'n.branch_id')->where('n.id', $nodeId)
            ->first(['n.id', 'n.code', 'n.name', 'b.timezone']);
        if ($product === null || $node === null) {
            return null;
        }
        $p = (array) $product;
        $n = (array) $node;
        $tz = (string) ($n['timezone'] ?: config('pos.display_timezone'));
        $fromUtc = CarbonImmutable::parse($from, $tz)->startOfDay()->utc()->format('Y-m-d H:i:s.v');
        $toUtc = CarbonImmutable::parse($to, $tz)->startOfDay()->addDay()->utc()->format('Y-m-d H:i:s.v');
        $page = max(1, $page);

        $scope = 'FROM stock_ledger sl JOIN locations l ON l.id = sl.location_id AND l.node_id = ?
                  WHERE sl.product_id = ? AND (? IS NULL OR sl.location_id = ?)';
        $base = [$nodeId, $productId, $locationId, $locationId];

        $opening = (string) (DB::selectOne("SELECT COALESCE(SUM(sl.base_qty), 0) AS q {$scope} AND sl.occurred_at < ?", [...$base, $fromUtc])->q ?? '0');
        $totals = (array) DB::selectOne(
            "SELECT COUNT(*) AS n, COALESCE(SUM(GREATEST(sl.base_qty, 0)), 0) AS qin, COALESCE(SUM(GREATEST(-sl.base_qty, 0)), 0) AS qout
             {$scope} AND sl.occurred_at >= ? AND sl.occurred_at < ?", [...$base, $fromUtc, $toUtc]);

        $rows = DB::select(
            "WITH ranged AS (
                 SELECT sl.id, sl.occurred_at, sl.created_at, sl.doc_type, sl.doc_id, l.code AS location_code, sl.expiry_date, sl.base_qty,
                        SUM(sl.base_qty) OVER (ORDER BY sl.occurred_at, sl.created_at, sl.id) AS running
                 {$scope} AND sl.occurred_at >= ? AND sl.occurred_at < ?
             )
             SELECT r.id, r.occurred_at, r.doc_type, r.doc_id, r.location_code, r.expiry_date, r.base_qty, r.running,
                    COALESCE(s.number, svs.number, sr.number, gr.number, dn.number, lt.number, sa.number) AS doc_number,
                    CAST(sa.stock_count_id IS NOT NULL AS SIGNED) AS from_count, u.full_name AS user_name
             FROM ranged r
             LEFT JOIN sales s ON r.doc_type = 'SALE' AND s.id = r.doc_id
             LEFT JOIN sale_voids sv ON r.doc_type = 'SALE_VOID' AND sv.id = r.doc_id
             LEFT JOIN sales svs ON svs.id = sv.sale_id
             LEFT JOIN sale_returns sr ON r.doc_type = 'SALE_RETURN' AND sr.id = r.doc_id
             LEFT JOIN goods_receipts gr ON r.doc_type = 'GOODS_RECEIPT' AND gr.id = r.doc_id
             LEFT JOIN delivery_notes dn ON r.doc_type = 'DELIVERY' AND dn.id = r.doc_id
             LEFT JOIN location_transfers lt ON r.doc_type = 'LOCATION_TRANSFER' AND lt.id = r.doc_id
             LEFT JOIN stock_adjustments sa ON r.doc_type = 'ADJUSTMENT' AND sa.id = r.doc_id
             LEFT JOIN users u ON u.id = COALESCE(s.created_by, sv.created_by, sr.created_by, gr.created_by, dn.created_by, lt.created_by, sa.created_by)
             ORDER BY r.occurred_at, r.created_at, r.id
             LIMIT ".self::CARD_PAGE.' OFFSET '.(($page - 1) * self::CARD_PAGE),
            [...$base, $fromUtc, $toUtc],
        );

        $qtyIn = Decimal::toString((string) $totals['qin']);
        $qtyOut = Decimal::toString((string) $totals['qout']);

        return [
            'product' => ['id' => (string) $p['id'], 'sku' => (string) $p['sku'], 'name' => (string) $p['name'],
                'base_unit' => (string) $p['base_unit'], 'allow_decimal' => (bool) $p['allow_decimal']],
            'node' => ['id' => (string) $n['id'], 'code' => (string) $n['code'], 'name' => (string) $n['name'], 'timezone' => $tz],
            'from' => $from, 'to' => $to, 'location_id' => $locationId,
            'opening' => Decimal::toString($opening),
            'total_in' => $qtyIn, 'total_out' => $qtyOut,
            'closing' => Decimal::toString(Decimal::of(Decimal::toString($opening))->plus($qtyIn)->minus($qtyOut)),
            'total_rows' => (int) $totals['n'], 'page' => $page, 'per_page' => self::CARD_PAGE,
            'rows' => array_map(function (object $row) use ($opening, $tz) {
                $r = (array) $row;
                $qty = Decimal::toString((string) $r['base_qty']);

                return [
                    'id' => (string) $r['id'],
                    'occurred_at' => CarbonImmutable::parse((string) $r['occurred_at'], 'UTC')->setTimezone($tz)->format('d/m/Y H:i'),
                    'doc_type' => (string) $r['doc_type'],
                    'doc_label' => self::label((string) $r['doc_type'], (int) $r['from_count'] === 1),
                    'doc_number' => $r['doc_number'] === null ? null : (string) $r['doc_number'],
                    'user_name' => $r['user_name'] === null ? null : (string) $r['user_name'],
                    'location_code' => (string) $r['location_code'],
                    'expiry_date' => $r['expiry_date'] === null ? null : CarbonImmutable::parse((string) $r['expiry_date'])->format('d/m/Y'),
                    'qty_in' => Decimal::of($qty)->isPositive() ? $qty : '0.0000',
                    'qty_out' => Decimal::of($qty)->isNegative() ? Decimal::toString(Decimal::of($qty)->negated()) : '0.0000',
                    'balance' => Decimal::toString(Decimal::of(Decimal::toString($opening))->plus(Decimal::toString((string) $r['running']))),
                ];
            }, $rows),
        ];
    }

    /** "Jenis Dokumen" like Pos.Shared.Stock.StockDocTypes.Label. */
    public static function label(string $docType, bool $fromStockCount): string
    {
        return match ($docType) {
            'SALE' => 'Penjualan',
            'SALE_VOID' => 'Void Penjualan',
            'SALE_RETURN' => 'Retur',
            'GOODS_RECEIPT' => 'Terima Barang',
            'DELIVERY', 'LOCATION_TRANSFER' => 'Mutasi',
            'ADJUSTMENT' => $fromStockCount ? 'Opname' : 'Penyesuaian',
            default => $docType,
        };
    }

    /**
     * Per product: the active unit with the largest conversion (ties: lowest sort order), like the node.
     *
     * @param  list<string>  $productIds
     * @return array<string, array{0: string, 1: string}> product id => [unit code, conversion]
     */
    private function largestUnits(array $productIds): array
    {
        if ($productIds === []) {
            return [];
        }
        $rows = DB::table('product_units as pu')->join('units as u', 'u.id', '=', 'pu.unit_id')
            ->whereIn('pu.product_id', $productIds)->whereNull('pu.deleted_at')->where('pu.conversion', '>', 0)
            ->orderBy('pu.product_id')->orderByDesc('pu.conversion')->orderBy('pu.sort_order')
            ->get(['pu.product_id', 'u.code', 'pu.conversion']);
        $result = [];
        foreach ($rows as $row) {
            $r = (array) $row;
            $result[(string) $r['product_id']] ??= [(string) $r['code'], (string) $r['conversion']];
        }

        return $result;
    }
}
