<?php

namespace App\Http\Controllers\Purchasing;

use App\Http\Controllers\Controller;
use App\Support\Catalog\ProductCatalog;
use App\Support\Decimal;
use App\Support\MasterData\MasterDataWriter;
use App\Support\Purchasing\PurchaseInvoices;
use Carbon\CarbonImmutable;
use Illuminate\Http\RedirectResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Collection;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Gate;
use Illuminate\Validation\Rule;
use Illuminate\Validation\ValidationException;
use Inertia\Inertia;
use Inertia\Response;
use stdClass;

/** Pembelian -> Faktur (purchase.view to read; purchase.invoice to write, post and reverse). */
class PurchaseInvoiceController extends Controller
{
    private const URL = '/pembelian/faktur';

    private const DECIMAL = 'regex:/^\d{1,14}(\.\d{1,4})?$/';

    public function index(Request $request): Response
    {
        $filters = [
            'status' => (string) $request->query('status', ''),
            'supplier_id' => (string) $request->query('supplier_id', ''),
            'from' => (string) $request->query('from', ''),
            'to' => (string) $request->query('to', ''),
            'q' => trim((string) $request->query('q', '')),
        ];
        $isDate = fn (string $v) => (bool) preg_match('/^\d{4}-\d{2}-\d{2}$/', $v);
        $page = DB::table('purchase_invoices as i')
            ->join('contacts as s', 's.id', '=', 'i.supplier_id')
            ->leftJoin('purchase_invoices as rv', 'rv.reverses_id', '=', 'i.id')
            ->when($filters['status'] !== '', fn ($q) => $q->where('i.status', $filters['status']))
            ->when($filters['supplier_id'] !== '', fn ($q) => $q->where('i.supplier_id', $filters['supplier_id']))
            ->when($isDate($filters['from']), fn ($q) => $q->where('i.invoice_date', '>=', $filters['from']))
            ->when($isDate($filters['to']), fn ($q) => $q->where('i.invoice_date', '<=', $filters['to']))
            ->when($filters['q'] !== '', fn ($q) => $q->where(fn ($w) => $w->where('i.number', 'like', '%'.$filters['q'].'%')
                ->orWhere('i.supplier_invoice_no', 'like', '%'.$filters['q'].'%')->orWhere('s.name', 'like', '%'.$filters['q'].'%')))
            ->orderByDesc('i.invoice_date')->orderByDesc('i.id')
            ->paginate(25, ['i.id', 'i.number', 'i.supplier_invoice_no', 'i.invoice_date', 'i.due_date', 'i.total', 'i.status',
                'i.reverses_id', 's.name as supplier_name', 'rv.number as reversed_by_number'])
            ->withQueryString();

        return Inertia::render('purchasing/invoices', [
            'filters' => $filters,
            'invoices' => $page->through(fn (stdClass $i): array => [
                'id' => (int) $i->id, 'number' => (string) $i->number, 'supplier_invoice_no' => $i->supplier_invoice_no,
                'invoice_date' => (string) $i->invoice_date, 'due_date' => $i->due_date, 'total' => Decimal::toString((string) $i->total),
                'status' => (string) $i->status, 'supplier_name' => (string) $i->supplier_name, 'is_reversal' => $i->reverses_id !== null,
                'reversed_by_number' => $i->reversed_by_number,
            ]),
            'statuses' => PurchaseInvoices::STATUS_LABELS,
            'suppliers' => $this->suppliers(),
        ]);
    }

    public function create(Request $request, PurchaseInvoices $invoices): Response
    {
        $supplier = (string) $request->query('supplier_id', '');

        return $this->form(null, $supplier, $supplier === '' ? [] : $invoices->uninvoiced($supplier));
    }

    public function edit(int $id, PurchaseInvoices $invoices): Response
    {
        $invoice = DB::table('purchase_invoices')->where('id', $id)->first();
        abort_if($invoice === null, 404);
        abort_if($invoice->status !== PurchaseInvoices::DRAFT, 409, 'Faktur yang sudah diposting tidak bisa diubah.');

        return $this->form($id, (string) $invoice->supplier_id, $invoices->uninvoiced((string) $invoice->supplier_id, $id));
    }

    public function store(Request $request, PurchaseInvoices $invoices): RedirectResponse
    {
        [$header, $lines] = $this->validated($request);
        $id = $invoices->saveDraft(null, $header, $lines, (string) $request->user()?->getAuthIdentifier());

        return $this->saved('Faktur disimpan sebagai draft.', self::URL."/{$id}");
    }

    public function update(Request $request, int $id, PurchaseInvoices $invoices): RedirectResponse
    {
        [$header, $lines] = $this->validated($request);
        $invoices->saveDraft($id, $header, $lines, (string) $request->user()?->getAuthIdentifier());

        return $this->saved('Faktur diperbarui.', self::URL."/{$id}");
    }

    public function show(int $id, PurchaseInvoices $invoices): Response
    {
        $invoice = DB::table('purchase_invoices as i')
            ->join('contacts as s', 's.id', '=', 'i.supplier_id')
            ->leftJoin('purchase_invoices as src', 'src.id', '=', 'i.reverses_id')
            ->leftJoin('purchase_invoices as rv', 'rv.reverses_id', '=', 'i.id')
            ->leftJoin('users as cu', 'cu.id', '=', 'i.created_by')
            ->leftJoin('users as pu', 'pu.id', '=', 'i.posted_by')
            ->where('i.id', $id)
            ->first(['i.*', 's.name as supplier_name', 'src.number as reverses_number', 'rv.id as reversed_by_id', 'rv.number as reversed_by_number',
                'cu.full_name as created_by_name', 'pu.full_name as posted_by_name']);
        abort_if($invoice === null, 404);
        $row = (array) $invoice;
        foreach (['subtotal', 'discount_amount', 'deduction_amount', 'tax_pct', 'tax_amount', 'total'] as $money) {
            $row[$money] = Decimal::toString((string) $row[$money]);
        }
        $row['posted_at'] = $row['posted_at'] === null ? null
            : CarbonImmutable::parse((string) $row['posted_at'], 'UTC')->setTimezone((string) config('pos.display_timezone'))->format('Y-m-d H:i');
        $row['paid'] = $invoices->paid($id);

        return Inertia::render('purchasing/invoice', [
            'invoice' => $row,
            'lines' => DB::table('purchase_invoice_lines as l')
                ->join('products as p', 'p.id', '=', 'l.product_id')
                ->join('product_units as pu', 'pu.id', '=', 'l.product_unit_id')
                ->join('units as u', 'u.id', '=', 'pu.unit_id')
                ->leftJoin('goods_receipt_lines as gl', 'gl.id', '=', 'l.goods_receipt_line_id')
                ->leftJoin('goods_receipts as r', 'r.id', '=', 'gl.goods_receipt_id')
                ->where('l.purchase_invoice_id', $id)->orderBy('l.line_no')
                ->get(['l.line_no', 'p.sku', 'p.name', 'u.code as unit_code', 'r.number as receipt_number', 'l.qty_kind', 'l.notes', 'l.qty', 'l.base_qty', 'l.unit_price',
                    'l.discount_amount', 'l.line_total', 'l.allocated_discount', 'l.tax_amount', 'l.base_unit_cost'])
                ->map(fn (stdClass $l) => (array) $l)->all(),
            'statuses' => PurchaseInvoices::STATUS_LABELS,
            'canEdit' => Gate::allows('purchase.invoice'),
        ]);
    }

    public function post(Request $request, int $id, PurchaseInvoices $invoices): RedirectResponse
    {
        $invoices->post($id, (string) $request->user()?->getAuthIdentifier());

        return $invoices->priceChanges($id) === []
            ? $this->saved('Faktur diposting.')
            : $this->saved('Faktur diposting. Ada harga beli yang berubah: periksa harga jual.', self::URL."/{$id}/harga");
    }

    public function cancel(int $id, PurchaseInvoices $invoices): RedirectResponse
    {
        $invoices->cancelDraft($id);

        return $this->saved('Draft faktur dibatalkan.');
    }

    public function reverse(Request $request, int $id, PurchaseInvoices $invoices): RedirectResponse
    {
        $data = $request->validate(['reason' => ['required', 'string', 'min:3', 'max:300']], ['reason.required' => 'Alasan wajib diisi.']);
        $newId = $invoices->reverse($id, (string) $request->user()?->getAuthIdentifier(), (string) $data['reason']);

        return $this->saved('Faktur balik dibuat; baris penerimaannya bisa difakturkan lagi.', self::URL."/{$newId}");
    }

    /** Price check after posting: purchase cost per base unit up/down, margin against the current selling price. */
    public function prices(int $id, PurchaseInvoices $invoices): Response
    {
        $invoice = DB::table('purchase_invoices')->where('id', $id)->first(['id', 'number', 'status']);
        abort_if($invoice === null, 404);

        return Inertia::render('purchasing/invoice-prices', [
            'invoice' => (array) $invoice,
            'items' => $invoice->status === PurchaseInvoices::POSTED ? $invoices->priceChanges($id) : [],
            'today' => ProductCatalog::today(),
            'canSetPrices' => Gate::allows('master.edit'),
        ]);
    }

    /** "Buat harga jual baru" for the checked rows only: a new price of the base unit (global, min qty 1), from the given day. */
    public function storePrices(Request $request, int $id, MasterDataWriter $writer): RedirectResponse
    {
        abort_unless(Gate::allows('master.edit'), 403);
        $data = $request->validate([
            'effective_from' => ['required', 'date_format:Y-m-d'],
            'items' => ['required', 'array', 'min:1'],
            'items.*.product_unit_id' => ['required', 'string', 'size:36'],
            'items.*.price' => ['required', 'string', self::DECIMAL],
        ], ['items.required' => 'Pilih minimal satu barang.']);
        DB::transaction(function () use ($data, $writer) {
            foreach ($data['items'] as $i => $item) {
                try {
                    ProductCatalog::addPrice($writer, (string) $item['product_unit_id'], (string) $item['price'], '1', (string) $data['effective_from'], null);
                } catch (ValidationException $e) {
                    throw ValidationException::withMessages(["items.{$i}.price" => collect($e->errors())->flatten()->first()]);
                }
            }
        });

        return $this->saved(count($data['items']).' harga jual baru disimpan.', self::URL."/{$id}");
    }

    /**
     * @param  list<array<string, mixed>>  $open
     */
    private function form(?int $id, string $supplier, array $open): Response
    {
        $invoice = null;
        $lines = [];
        if ($id !== null) {
            $invoice = (array) DB::table('purchase_invoices')->where('id', $id)->first(['id', 'number', 'supplier_id', 'supplier_invoice_no',
                'invoice_date', 'due_date', 'discount_amount', 'deduction_amount', 'tax_pct', 'notes']);
            $lines = DB::table('purchase_invoice_lines')->where('purchase_invoice_id', $id)->orderBy('line_no')
                ->get(['goods_receipt_line_id', 'qty_kind as kind', 'qty', 'unit_price', 'discount_amount', 'notes'])->map(fn (stdClass $l) => (array) $l)->all();
        }

        return Inertia::render('purchasing/invoice-form', [
            'invoice' => $invoice,
            'lines' => $lines,
            'supplierId' => $supplier,
            'open' => $open,
            'today' => CarbonImmutable::now((string) config('pos.display_timezone'))->format('Y-m-d'),
            'pkp' => PurchaseInvoices::isPkp(),
            'suppliers' => $this->suppliers(),
        ]);
    }

    /** @return array{0: array{supplier_id: string, supplier_invoice_no: ?string, invoice_date: string, due_date: ?string, discount_amount: string, deduction_amount: string, tax_pct: string, notes: ?string}, 1: list<array{goods_receipt_line_id: string, kind: string, qty: string, unit_price: string, discount_amount: string, notes: ?string}>} */
    private function validated(Request $request): array
    {
        $data = $request->validate([
            'supplier_id' => ['required', 'string', Rule::exists('contacts', 'id')->where('is_supplier', true)->whereNull('deleted_at')],
            'supplier_invoice_no' => ['nullable', 'string', 'max:60'],
            'invoice_date' => ['required', 'date_format:Y-m-d'],
            'due_date' => ['nullable', 'date_format:Y-m-d', 'after_or_equal:invoice_date'],
            'discount_amount' => ['required', 'string', self::DECIMAL],
            'deduction_amount' => ['required', 'string', self::DECIMAL],
            'tax_pct' => ['required', 'string', self::DECIMAL],
            'notes' => ['nullable', 'string', 'max:2000'],
            'lines' => ['required', 'array', 'min:1', 'max:500'],
            'lines.*.goods_receipt_line_id' => ['required', 'string', 'size:36'],
            'lines.*.kind' => ['nullable', Rule::in([PurchaseInvoices::GOOD, PurchaseInvoices::DAMAGED_KIND])],
            'lines.*.notes' => ['nullable', 'string', 'max:300'],
            'lines.*.qty' => ['required', 'string', self::DECIMAL, 'not_regex:/^0+(\.0+)?$/'],
            'lines.*.unit_price' => ['required', 'string', self::DECIMAL],
            'lines.*.discount_amount' => ['required', 'string', self::DECIMAL],
        ], [
            'lines.required' => 'Pilih minimal satu baris penerimaan.',
            'lines.*.qty.not_regex' => 'Qty harus lebih dari 0.',
            'due_date.after_or_equal' => 'Jatuh tempo tidak boleh sebelum tanggal faktur.',
            'regex' => 'Angka tidak valid.',
        ]);
        $text = fn (mixed $v): ?string => trim((string) $v) === '' ? null : trim((string) $v);

        return [
            [
                'supplier_id' => (string) $data['supplier_id'], 'supplier_invoice_no' => $text($data['supplier_invoice_no'] ?? null),
                'invoice_date' => (string) $data['invoice_date'], 'due_date' => $text($data['due_date'] ?? null),
                'discount_amount' => (string) $data['discount_amount'], 'deduction_amount' => (string) $data['deduction_amount'],
                'tax_pct' => (string) $data['tax_pct'], 'notes' => $text($data['notes'] ?? null),
            ],
            array_values(array_map(fn (array $l) => [
                'goods_receipt_line_id' => (string) $l['goods_receipt_line_id'], 'kind' => (string) ($l['kind'] ?? PurchaseInvoices::GOOD),
                'notes' => isset($l['notes']) && trim((string) $l['notes']) !== '' ? trim((string) $l['notes']) : null, 'qty' => (string) $l['qty'],
                'unit_price' => (string) $l['unit_price'], 'discount_amount' => (string) $l['discount_amount'],
            ], $data['lines'])),
        ];
    }

    /** @return Collection<int, stdClass> */
    private function suppliers(): Collection
    {
        return DB::table('contacts')->where('is_supplier', true)->whereNull('deleted_at')->orderBy('name')
            ->get(['id', 'code', 'name', 'payment_term_days']);
    }
}
