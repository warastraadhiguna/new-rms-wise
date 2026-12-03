<?php

namespace App\Http\Controllers\Purchasing;

use App\Http\Controllers\Controller;
use App\Support\Decimal;
use App\Support\Purchasing\PurchaseOrderPdf;
use App\Support\Purchasing\PurchaseOrders;
use Carbon\CarbonImmutable;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\RedirectResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Collection;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\Rule;
use Inertia\Inertia;
use Inertia\Response;
use stdClass;

/** Pembelian -> PO (purchase.view to read; purchase.order to write, send, close and cancel). */
class PurchaseOrderController extends Controller
{
    private const URL = '/pembelian/po';

    private const DECIMAL = 'regex:/^\d{1,14}(\.\d{1,4})?$/';

    public function index(Request $request): Response
    {
        $filters = [
            'status' => (string) $request->query('status', ''),
            'supplier_id' => (string) $request->query('supplier_id', ''),
            'node_id' => (string) $request->query('node_id', ''),
            'from' => (string) $request->query('from', ''),
            'to' => (string) $request->query('to', ''),
            'q' => trim((string) $request->query('q', '')),
        ];
        $openLines = 'SELECT COUNT(*) FROM purchase_order_lines l WHERE l.purchase_order_id = o.id
            AND COALESCE((SELECT SUM(g.base_qty + g.damaged_base_qty) FROM goods_receipt_lines g
                          WHERE g.purchase_order_line_id = l.id), 0) < l.qty * l.conversion';
        $received = 'EXISTS (SELECT 1 FROM goods_receipt_lines g JOIN purchase_order_lines l ON l.id = g.purchase_order_line_id
            WHERE l.purchase_order_id = o.id)';

        $page = DB::table('purchase_orders as o')
            ->join('contacts as s', 's.id', '=', 'o.supplier_id')
            ->join('nodes as n', 'n.id', '=', 'o.target_node_id')
            ->when($filters['status'] !== '', fn ($q) => $q->where('o.status', $filters['status']))
            ->when($filters['supplier_id'] !== '', fn ($q) => $q->where('o.supplier_id', $filters['supplier_id']))
            ->when($filters['node_id'] !== '', fn ($q) => $q->where('o.target_node_id', $filters['node_id']))
            ->when($this->isDate($filters['from']), fn ($q) => $q->where('o.order_date', '>=', $filters['from']))
            ->when($this->isDate($filters['to']), fn ($q) => $q->where('o.order_date', '<=', $filters['to']))
            ->when($filters['q'] !== '', fn ($q) => $q->where(fn ($w) => $w->where('o.number', 'like', '%'.$filters['q'].'%')
                ->orWhere('s.name', 'like', '%'.$filters['q'].'%')))
            ->orderByDesc('o.order_date')->orderByDesc('o.number')
            ->select(['o.id', 'o.number', 'o.order_date', 'o.expected_date', 'o.status', 's.name as supplier_name',
                'n.code as node_code', 'n.name as node_name'])
            ->selectRaw('(SELECT COALESCE(SUM(l.qty * l.unit_price), 0) FROM purchase_order_lines l WHERE l.purchase_order_id = o.id) AS total')
            ->selectRaw("({$openLines}) AS open_lines")
            ->selectRaw("{$received} AS any_received")
            ->paginate(25)->withQueryString();

        return Inertia::render('purchasing/orders', [
            'filters' => $filters,
            'orders' => $page->through(fn (stdClass $o): array => [
                'id' => (string) $o->id, 'number' => (string) $o->number, 'order_date' => (string) $o->order_date,
                'expected_date' => $o->expected_date === null ? null : (string) $o->expected_date, 'status' => (string) $o->status,
                'supplier_name' => (string) $o->supplier_name, 'node_code' => (string) $o->node_code, 'node_name' => (string) $o->node_name,
                'total' => Decimal::toString((string) $o->total),
                'receive_state' => (int) $o->open_lines === 0 ? 'COMPLETE' : ((bool) $o->any_received ? 'PARTIAL' : 'NONE'),
            ]),
            'statuses' => PurchaseOrders::STATUS_LABELS,
            'suppliers' => $this->suppliers(),
            'nodes' => $this->nodes(),
        ]);
    }

    public function create(): Response
    {
        return $this->form(null);
    }

    public function edit(string $id): Response
    {
        $order = DB::table('purchase_orders')->where('id', $id)->first();
        abort_if($order === null, 404);
        if ($order->status !== PurchaseOrders::DRAFT) {
            abort(409, 'PO yang sudah dikirim tidak bisa diubah.');
        }

        return $this->form($id);
    }

    public function store(Request $request, PurchaseOrders $orders): RedirectResponse
    {
        [$header, $lines] = $this->validated($request);
        $id = $orders->saveDraft(null, $header, $lines, (string) $request->user()?->getAuthIdentifier());

        return $this->saved('PO disimpan sebagai draft.', self::URL."/{$id}");
    }

    public function update(Request $request, string $id, PurchaseOrders $orders): RedirectResponse
    {
        [$header, $lines] = $this->validated($request);
        $orders->saveDraft($id, $header, $lines, (string) $request->user()?->getAuthIdentifier());

        return $this->saved('PO diperbarui.', self::URL."/{$id}");
    }

    public function show(string $id, PurchaseOrders $orders): Response
    {
        $order = $this->header($id);

        return Inertia::render('purchasing/order', [
            'order' => $order + ['receive_state' => $orders->receiveState($id)],
            'lines' => $orders->lines($id),
            'receipts' => DB::table('goods_receipts as r')
                ->join('nodes as n', 'n.id', '=', 'r.node_id')
                ->leftJoin('users as u', 'u.id', '=', 'r.created_by')
                ->where('r.purchase_order_id', $id)->orderBy('r.received_at')
                ->get(['r.id', 'r.number', 'r.received_at', 'r.supplier_doc_no', 'n.code as node_code', 'u.full_name as created_by_name'])
                ->map(fn (stdClass $r) => ['received_at' => $this->local((string) $r->received_at)] + (array) $r)->all(),
            'statuses' => PurchaseOrders::STATUS_LABELS,
            'canEdit' => request()->user()?->can('purchase.order') ?? false,
        ]);
    }

    public function send(Request $request, string $id, PurchaseOrders $orders): RedirectResponse
    {
        $orders->send($id, (string) $request->user()?->getAuthIdentifier());

        return $this->saved('PO dikirim ke node tujuan.');
    }

    public function close(Request $request, string $id, PurchaseOrders $orders): RedirectResponse
    {
        $data = $request->validate(['reason' => ['nullable', 'string', 'max:300']]);
        $orders->close($id, (string) $request->user()?->getAuthIdentifier(), isset($data['reason']) ? (string) $data['reason'] : null);

        return $this->saved('PO ditutup.');
    }

    public function cancel(Request $request, string $id, PurchaseOrders $orders): RedirectResponse
    {
        $data = $request->validate(['reason' => ['required', 'string', 'min:3', 'max:300']], ['reason.required' => 'Alasan wajib diisi.']);
        $orders->cancel($id, (string) $request->user()?->getAuthIdentifier(), (string) $data['reason']);

        return $this->saved('PO dibatalkan.');
    }

    public function pdf(string $id, PurchaseOrders $orders, PurchaseOrderPdf $pdf): \Symfony\Component\HttpFoundation\Response
    {
        $order = $this->header($id);
        abort_if($order['status'] === PurchaseOrders::CANCELLED, 409, 'PO batal tidak dicetak.');

        return response($pdf->render($order, $orders->lines($id)), 200, [
            'Content-Type' => 'application/pdf',
            'Content-Disposition' => 'inline; filename="'.$order['number'].'.pdf"',
        ]);
    }

    /**
     * Product search for the PO form: SKU, name or barcode; each product with its units and the supplier's last price
     * per unit (null = never ordered from this supplier).
     */
    public function products(Request $request, PurchaseOrders $orders): JsonResponse
    {
        $q = trim((string) $request->query('q', ''));
        $supplier = (string) $request->query('supplier_id', '');
        if ($q === '') {
            return response()->json([]);
        }
        $products = DB::table('products as p')
            ->whereNull('p.deleted_at')->where('p.status', '!=', 'INACTIVE')
            ->where(fn ($w) => $w->where('p.sku', $q)->orWhere('p.name', 'like', '%'.$q.'%')
                ->orWhereIn('p.id', DB::table('product_barcodes as b')->join('product_units as pu', 'pu.id', '=', 'b.product_unit_id')
                    ->where('b.barcode', $q)->whereNull('b.deleted_at')->select('pu.product_id')))
            ->orderByRaw('p.sku = ? DESC', [$q])->orderBy('p.name')->limit(20)
            ->get(['p.id', 'p.sku', 'p.name']);
        $units = DB::table('product_units as pu')->join('units as u', 'u.id', '=', 'pu.unit_id')
            ->whereIn('pu.product_id', $products->pluck('id'))->whereNull('pu.deleted_at')
            ->orderByDesc('pu.is_default_purchase')->orderBy('pu.conversion')
            ->get(['pu.id', 'pu.product_id', 'u.code', 'pu.conversion', 'pu.is_default_purchase'])->groupBy('product_id');

        return response()->json($products->map(fn (stdClass $p) => [
            'id' => (string) $p->id, 'sku' => (string) $p->sku, 'name' => (string) $p->name,
            'units' => ($units[$p->id] ?? collect())->map(fn (stdClass $u) => [
                'id' => (string) $u->id, 'code' => (string) $u->code, 'conversion' => Decimal::toString((string) $u->conversion),
                'is_default_purchase' => (bool) $u->is_default_purchase,
                'last_price' => $supplier === '' ? null : $orders->lastPrice($supplier, (string) $u->id),
            ])->values()->all(),
        ])->all());
    }

    private function form(?string $id): Response
    {
        $order = null;
        $lines = [];
        if ($id !== null) {
            $order = (array) DB::table('purchase_orders')->where('id', $id)
                ->first(['id', 'number', 'supplier_id', 'sales_rep_id', 'target_node_id', 'order_date', 'expected_date', 'notes']);
            $lines = DB::table('purchase_order_lines as l')
                ->join('products as p', 'p.id', '=', 'l.product_id')
                ->where('l.purchase_order_id', $id)->orderBy('l.line_no')
                ->get(['l.product_id', 'p.sku', 'p.name', 'l.product_unit_id', 'l.qty', 'l.unit_price'])
                ->map(fn (stdClass $l) => (array) $l)->all();
            $units = DB::table('product_units as pu')->join('units as u', 'u.id', '=', 'pu.unit_id')
                ->whereIn('pu.product_id', array_column($lines, 'product_id'))->whereNull('pu.deleted_at')
                ->orderBy('pu.conversion')->get(['pu.id', 'pu.product_id', 'u.code', 'pu.conversion'])->groupBy('product_id');
            foreach ($lines as &$line) {
                $line['units'] = ($units[$line['product_id']] ?? collect())->map(fn (stdClass $u) => [
                    'id' => (string) $u->id, 'code' => (string) $u->code, 'conversion' => Decimal::toString((string) $u->conversion),
                ])->values()->all();
                $line['qty'] = Decimal::toString((string) $line['qty']);
                $line['unit_price'] = Decimal::toString((string) $line['unit_price']);
            }
            unset($line);
        }

        return Inertia::render('purchasing/order-form', [
            'order' => $order,
            'lines' => $lines,
            'today' => CarbonImmutable::now((string) config('pos.display_timezone'))->format('Y-m-d'),
            'suppliers' => $this->suppliers(),
            'reps' => DB::table('sales_reps')->whereNull('deleted_at')->where('is_active', true)->orderBy('name')->get(['id', 'supplier_id', 'name']),
            'nodes' => $this->nodes(),
        ]);
    }

    /** @return array{0: array{supplier_id: string, sales_rep_id: ?string, target_node_id: string, order_date: string, expected_date: ?string, notes: ?string}, 1: list<array{product_unit_id: string, qty: string, unit_price: string}>} */
    private function validated(Request $request): array
    {
        $data = $request->validate([
            'supplier_id' => ['required', 'string', Rule::exists('contacts', 'id')->where('is_supplier', true)->whereNull('deleted_at')],
            'sales_rep_id' => ['nullable', 'string', Rule::exists('sales_reps', 'id')->where('supplier_id', $request->input('supplier_id'))->whereNull('deleted_at')],
            'target_node_id' => ['required', 'string', Rule::exists('nodes', 'id')->whereNull('deleted_at')->where('is_active', true)->whereNot('type', 'HQ')],
            'order_date' => ['required', 'date_format:Y-m-d'],
            'expected_date' => ['nullable', 'date_format:Y-m-d', 'after_or_equal:order_date'],
            'notes' => ['nullable', 'string', 'max:2000'],
            'lines' => ['required', 'array', 'min:1', 'max:500'],
            'lines.*.product_unit_id' => ['required', 'string', 'size:36'],
            'lines.*.qty' => ['required', 'string', self::DECIMAL, 'not_regex:/^0+(\.0+)?$/'],
            'lines.*.unit_price' => ['required', 'string', self::DECIMAL],
        ], [
            'lines.required' => 'PO harus berisi minimal satu barang.',
            'lines.*.qty.not_regex' => 'Qty harus lebih dari 0.',
            'lines.*.qty.regex' => 'Qty tidak valid.',
            'lines.*.unit_price.regex' => 'Harga tidak valid.',
            'expected_date.after_or_equal' => 'Perkiraan tiba tidak boleh sebelum tanggal PO.',
        ]);
        $text = fn (mixed $v): ?string => trim((string) $v) === '' ? null : trim((string) $v);

        return [
            [
                'supplier_id' => (string) $data['supplier_id'],
                'sales_rep_id' => $text($data['sales_rep_id'] ?? null),
                'target_node_id' => (string) $data['target_node_id'],
                'order_date' => (string) $data['order_date'],
                'expected_date' => $text($data['expected_date'] ?? null),
                'notes' => $text($data['notes'] ?? null),
            ],
            array_values(array_map(fn (array $l) => [
                'product_unit_id' => (string) $l['product_unit_id'], 'qty' => (string) $l['qty'], 'unit_price' => (string) $l['unit_price'],
            ], $data['lines'])),
        ];
    }

    /** @return array<string, mixed> */
    private function header(string $id): array
    {
        $order = DB::table('purchase_orders as o')
            ->join('contacts as s', 's.id', '=', 'o.supplier_id')
            ->join('nodes as n', 'n.id', '=', 'o.target_node_id')
            ->leftJoin('sales_reps as r', 'r.id', '=', 'o.sales_rep_id')
            ->leftJoin('users as cu', 'cu.id', '=', 'o.created_by')
            ->leftJoin('users as su', 'su.id', '=', 'o.sent_by')
            ->leftJoin('users as xu', 'xu.id', '=', 'o.closed_by')
            ->where('o.id', $id)
            ->first(['o.id', 'o.number', 'o.status', 'o.order_date', 'o.expected_date', 'o.notes', 'o.sent_at', 'o.closed_at',
                'o.close_reason', 'o.created_at', 's.id as supplier_id', 's.code as supplier_code', 's.name as supplier_name',
                's.address as supplier_address', 's.phone as supplier_phone', 'r.name as sales_rep_name', 'n.code as node_code',
                'n.name as node_name', 'n.type as node_type', 'cu.full_name as created_by_name', 'su.full_name as sent_by_name',
                'xu.full_name as closed_by_name']);
        abort_if($order === null, 404);
        $row = (array) $order;
        foreach (['sent_at', 'closed_at', 'created_at'] as $time) {
            $row[$time] = $row[$time] === null ? null : $this->local((string) $row[$time]);
        }

        return $row;
    }

    private function local(string $utc): string
    {
        return CarbonImmutable::parse($utc, 'UTC')->setTimezone((string) config('pos.display_timezone'))->format('Y-m-d H:i');
    }

    private function isDate(string $value): bool
    {
        return (bool) preg_match('/^\d{4}-\d{2}-\d{2}$/', $value);
    }

    /** @return Collection<int, stdClass> */
    private function suppliers(): Collection
    {
        return DB::table('contacts')->where('is_supplier', true)->whereNull('deleted_at')->where('is_active', true)
            ->orderBy('name')->get(['id', 'code', 'name', 'payment_term_days']);
    }

    /** @return Collection<int, stdClass> */
    private function nodes(): Collection
    {
        return DB::table('nodes')->whereNull('deleted_at')->where('type', '!=', 'HQ')->orderBy('code')->get(['id', 'code', 'name', 'type']);
    }
}
