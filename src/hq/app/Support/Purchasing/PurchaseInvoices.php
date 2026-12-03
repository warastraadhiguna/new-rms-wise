<?php

namespace App\Support\Purchasing;

use App\Support\Decimal;
use App\Support\Documents\DocumentNumbers;
use App\Support\MasterData\MasterDataWriter;
use App\Support\Settings;
use Brick\Math\BigDecimal;
use Brick\Math\RoundingMode;
use Carbon\CarbonImmutable;
use Illuminate\Database\QueryException;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\ValidationException;
use InvalidArgumentException;

/**
 * Faktur pembelian (HQ-internal): made from the goods receipt lines of one supplier that are not invoiced yet (good +
 * damaged base qty minus what DRAFT and POSTED invoices already hold), price from the PO (editable), discounts, PPN.
 * DRAFT -> POSTED (locked) | CANCELLED (draft). A posted invoice is corrected by a reversing invoice (negated lines,
 * posted at once, only while nothing was paid): both then owe nothing and the receipt lines are free to invoice again.
 */
final class PurchaseInvoices
{
    public const DRAFT = 'DRAFT';

    public const POSTED = 'POSTED';

    public const CANCELLED = 'CANCELLED';

    /** Invoice line kinds: the good quantity of a receipt line, or (on purpose, with a note) its damaged quantity. */
    public const GOOD = 'GOOD';

    public const DAMAGED_KIND = 'DAMAGED';

    public const STATUS_LABELS = [self::DRAFT => 'Draft', self::POSTED => 'Posted', self::CANCELLED => 'Batal'];

    public function __construct(private readonly MasterDataWriter $writer) {}

    /**
     * What is left to invoice of the supplier's goods receipt lines, oldest first, one entry per line and kind: GOOD (the
     * good quantity, invoiced by default) and DAMAGED (the damaged quantity, invoiced only when ticked on purpose).
     * Quantities in the receipt line's unit; key = "{goods_receipt_line_id}:{kind}".
     *
     * @param  list<string>|null  $onlyLines  only these receipt lines
     * @return list<array{key: string, kind: string, goods_receipt_line_id: string, receipt_number: string, received_at: string,
     *     node_code: string, po_number: ?string, product_id: string, sku: string, name: string, product_unit_id: string,
     *     unit_code: string, conversion: string, received_qty: string, remaining_qty: string, remaining_base_qty: string,
     *     unit_price: string}>
     */
    public function uninvoiced(string $supplierId, ?int $exceptInvoiceId = null, ?array $onlyLines = null): array
    {
        $invoiced = DB::table('purchase_invoice_lines as il')
            ->join('purchase_invoices as i', 'i.id', '=', 'il.purchase_invoice_id')
            ->whereIn('i.status', [self::DRAFT, self::POSTED])
            ->when($exceptInvoiceId !== null, fn ($q) => $q->where('i.id', '!=', $exceptInvoiceId))
            ->whereNotNull('il.goods_receipt_line_id')
            ->groupBy('il.goods_receipt_line_id')
            ->selectRaw("il.goods_receipt_line_id AS id,
                SUM(CASE WHEN il.qty_kind = 'DAMAGED' THEN 0 ELSE il.base_qty END) AS good,
                SUM(CASE WHEN il.qty_kind = 'DAMAGED' THEN il.base_qty ELSE 0 END) AS damaged");

        $rows = DB::table('goods_receipt_lines as l')
            ->join('goods_receipts as r', 'r.id', '=', 'l.goods_receipt_id')
            ->join('nodes as n', 'n.id', '=', 'r.node_id')
            ->join('products as p', 'p.id', '=', 'l.product_id')
            ->join('product_units as pu', 'pu.id', '=', 'l.product_unit_id')
            ->join('units as u', 'u.id', '=', 'pu.unit_id')
            ->leftJoin('purchase_orders as o', 'o.id', '=', 'r.purchase_order_id')
            ->leftJoin('purchase_order_lines as pol', 'pol.id', '=', 'l.purchase_order_line_id')
            ->leftJoinSub($invoiced, 'inv', 'inv.id', '=', 'l.id')
            ->where('r.supplier_id', $supplierId)
            ->when($onlyLines !== null, fn ($q) => $q->whereIn('l.id', $onlyLines))
            ->whereRaw('(l.base_qty - COALESCE(inv.good, 0) > 0 OR l.damaged_base_qty - COALESCE(inv.damaged, 0) > 0)')
            ->orderBy('r.received_at')->orderBy('r.number')->orderBy('l.line_no')
            ->get(['l.id', 'r.number', 'r.received_at', 'n.code as node_code', 'o.number as po_number', 'l.product_id', 'p.sku', 'p.name',
                'l.product_unit_id', 'u.code as unit_code', 'l.conversion', 'l.base_qty', 'l.damaged_base_qty', 'l.unit_cost',
                'pol.unit_price as po_price', 'inv.good', 'inv.damaged']);

        $result = [];
        foreach ($rows as $l) {
            $row = (array) $l;
            $conversion = Decimal::of((string) $row['conversion']);
            // The PO price is per PO unit; the receipt line is in the same unit (Terima Barang receives in the PO unit).
            $price = $row['po_price'] ?? $row['unit_cost'] ?? '0';
            foreach ([self::GOOD => ['base_qty', 'good'], self::DAMAGED_KIND => ['damaged_base_qty', 'damaged']] as $kind => [$receivedColumn, $invoicedColumn]) {
                $received = Decimal::of((string) $row[$receivedColumn]);
                $remainingBase = $received->minus(Decimal::of((string) ($row[$invoicedColumn] ?? '0')));
                if (! $remainingBase->isPositive()) {
                    continue;
                }
                $result[] = [
                    'key' => $row['id'].':'.$kind, 'kind' => $kind,
                    'goods_receipt_line_id' => (string) $row['id'], 'receipt_number' => (string) $row['number'],
                    'received_at' => CarbonImmutable::parse((string) $row['received_at'], 'UTC')->setTimezone((string) config('pos.display_timezone'))->format('Y-m-d H:i'),
                    'node_code' => (string) $row['node_code'], 'po_number' => $row['po_number'] === null ? null : (string) $row['po_number'],
                    'product_id' => (string) $row['product_id'], 'sku' => (string) $row['sku'], 'name' => (string) $row['name'],
                    'product_unit_id' => (string) $row['product_unit_id'], 'unit_code' => (string) $row['unit_code'],
                    'conversion' => Decimal::toString($conversion),
                    'received_qty' => Decimal::toString($received->dividedBy($conversion, Decimal::SCALE, RoundingMode::HalfUp)),
                    'remaining_qty' => Decimal::toString($remainingBase->dividedBy($conversion, Decimal::SCALE, RoundingMode::HalfUp)),
                    'remaining_base_qty' => Decimal::toString($remainingBase),
                    'unit_price' => Decimal::toString((string) $price),
                ];
            }
        }

        return $result;
    }

    /**
     * Creates or replaces a draft.
     *
     * @param  array{supplier_id: string, supplier_invoice_no: ?string, invoice_date: string, due_date: ?string,
     *     discount_amount: string, deduction_amount: string, tax_pct: string, notes: ?string}  $header
     * @param  list<array{goods_receipt_line_id: string, kind: string, qty: string, unit_price: string, discount_amount: string, notes: ?string}>  $lines
     */
    public function saveDraft(?int $id, array $header, array $lines, string $userId): int
    {
        try {
            return DB::transaction(function () use ($id, $header, $lines, $userId) {
                // One supplier's invoices are made one at a time: the remaining quantities cannot be taken twice.
                DB::table('contacts')->where('id', $header['supplier_id'])->lockForUpdate()->first();
                $old = null;
                if ($id !== null) {
                    $old = $this->lock($id);
                    if ($old['status'] !== self::DRAFT) {
                        throw ValidationException::withMessages(['status' => 'Faktur yang sudah diposting tidak bisa diubah.']);
                    }
                    if ($old['supplier_id'] !== $header['supplier_id']) {
                        throw ValidationException::withMessages(['supplier_id' => 'Supplier faktur tidak bisa diganti.']);
                    }
                }
                [$computed, $rows, $orderId, $taxInCost] = $this->compute($header, $lines, $id);
                $values = [
                    'supplier_id' => $header['supplier_id'], 'supplier_invoice_no' => $header['supplier_invoice_no'],
                    'purchase_order_id' => $orderId, 'invoice_date' => $header['invoice_date'],
                    'due_date' => $header['due_date'] ?? $this->defaultDue($header['supplier_id'], $header['invoice_date']),
                    'subtotal' => $computed['subtotal'], 'discount_amount' => $computed['discount_amount'],
                    'deduction_amount' => $computed['deduction_amount'], 'tax_pct' => $computed['tax_pct'], 'tax_in_cost' => $taxInCost,
                    'tax_amount' => $computed['tax_amount'], 'total' => $computed['total'], 'notes' => $header['notes'],
                    'updated_at' => $this->now(),
                ];
                if ($id === null) {
                    $id = (int) DB::table('purchase_invoices')->insertGetId($values + [
                        'number' => DocumentNumbers::next(DocumentNumbers::PURCHASE_INVOICE), 'status' => self::DRAFT,
                        'created_by' => $userId, 'created_at' => $this->now(),
                    ]);
                } else {
                    DB::table('purchase_invoices')->where('id', $id)->update($values);
                    // A draft is HQ-internal and nothing refers to its lines: they are replaced.
                    DB::table('purchase_invoice_lines')->where('purchase_invoice_id', $id)->delete();
                }
                DB::table('purchase_invoice_lines')->insert(array_map(fn (array $r) => $r + ['purchase_invoice_id' => $id], $rows));
                $this->writer->auditDocument('purchase_invoices', (string) $id, $old === null ? 'CREATE' : 'UPDATE', $old, $this->snapshot($id));

                return $id;
            });
        } catch (QueryException $e) {
            if (($e->errorInfo[1] ?? null) === 1062 && str_contains($e->getMessage(), 'supplier_no')) {
                throw ValidationException::withMessages(['supplier_invoice_no' => 'No faktur supplier ini sudah dipakai faktur lain.']);
            }
            throw $e;
        }
    }

    /** DRAFT -> POSTED: checked again against what is still uninvoiced, then locked for good. */
    public function post(int $id, string $userId): void
    {
        DB::transaction(function () use ($id, $userId) {
            $old = $this->lock($id);
            if ($old['status'] !== self::DRAFT) {
                throw ValidationException::withMessages(['status' => 'Hanya faktur draft yang bisa diposting.']);
            }
            DB::table('contacts')->where('id', $old['supplier_id'])->lockForUpdate()->first();
            $lines = DB::table('purchase_invoice_lines')->where('purchase_invoice_id', $id)->get(['goods_receipt_line_id', 'qty_kind', 'base_qty']);
            $open = collect($this->uninvoiced((string) $old['supplier_id'], $id, array_values($lines->pluck('goods_receipt_line_id')->filter()->map(fn ($v) => (string) $v)->all())))
                ->keyBy('key');
            foreach ($lines as $line) {
                $left = $open[$line->goods_receipt_line_id.':'.$line->qty_kind]['remaining_base_qty'] ?? '0';
                if (Decimal::compare((string) $line->base_qty, $left) > 0) {
                    throw ValidationException::withMessages(['lines' => 'Ada baris penerimaan yang sudah difakturkan di faktur lain; ubah draft ini dulu.']);
                }
            }
            DB::table('purchase_invoices')->where('id', $id)->update([
                'status' => self::POSTED, 'posted_at' => $this->now(), 'posted_by' => $userId, 'updated_at' => $this->now(),
            ]);
            $this->writer->auditDocument('purchase_invoices', (string) $id, 'POST', $old, $this->snapshot($id));
        });
    }

    public function cancelDraft(int $id): void
    {
        DB::transaction(function () use ($id) {
            $old = $this->lock($id);
            if ($old['status'] !== self::DRAFT) {
                throw ValidationException::withMessages(['status' => 'Faktur posted dikoreksi dengan faktur balik, bukan dibatalkan.']);
            }
            DB::table('purchase_invoices')->where('id', $id)->update(['status' => self::CANCELLED, 'updated_at' => $this->now()]);
            $this->writer->auditDocument('purchase_invoices', (string) $id, 'CANCEL', $old, $this->snapshot($id));
        });
    }

    /** "Buat Faktur Balik": a posted invoice nothing was paid on gets its negated copy (posted at once). */
    public function reverse(int $id, string $userId, string $reason): int
    {
        return DB::transaction(function () use ($id, $userId, $reason) {
            $old = $this->lock($id);
            if ($old['status'] !== self::POSTED || $old['reverses_id'] !== null) {
                throw ValidationException::withMessages(['status' => 'Hanya faktur posted (bukan faktur balik) yang bisa dibalik.']);
            }
            if (DB::table('purchase_invoices')->where('reverses_id', $id)->exists()) {
                throw ValidationException::withMessages(['status' => 'Faktur ini sudah dibalik.']);
            }
            if (Decimal::compare($this->paid($id), '0') !== 0) {
                throw ValidationException::withMessages(['status' => 'Faktur ini sudah ada pembayarannya; faktur balik belum bisa dibuat.']);
            }
            $neg = fn (mixed $v) => Decimal::toString(Decimal::of((string) $v)->negated());
            $newId = (int) DB::table('purchase_invoices')->insertGetId([
                'number' => DocumentNumbers::next(DocumentNumbers::PURCHASE_INVOICE), 'supplier_invoice_no' => null,
                'supplier_id' => $old['supplier_id'], 'purchase_order_id' => $old['purchase_order_id'],
                'invoice_date' => CarbonImmutable::now((string) config('pos.display_timezone'))->format('Y-m-d'), 'due_date' => $old['due_date'],
                'subtotal' => $neg($old['subtotal']), 'discount_amount' => $neg($old['discount_amount']),
                'deduction_amount' => $neg($old['deduction_amount']), 'tax_pct' => $old['tax_pct'], 'tax_in_cost' => $old['tax_in_cost'], 'tax_amount' => $neg($old['tax_amount']),
                'total' => $neg($old['total']), 'status' => self::POSTED, 'posted_at' => $this->now(), 'posted_by' => $userId,
                'reverses_id' => $id, 'notes' => 'Balik '.$old['number'].': '.trim($reason), 'created_by' => $userId,
                'created_at' => $this->now(), 'updated_at' => $this->now(),
            ]);
            $lines = DB::table('purchase_invoice_lines')->where('purchase_invoice_id', $id)->orderBy('line_no')->get();
            DB::table('purchase_invoice_lines')->insert($lines->map(fn (object $l) => [
                'purchase_invoice_id' => $newId, 'line_no' => $l->line_no, 'goods_receipt_line_id' => $l->goods_receipt_line_id, 'qty_kind' => $l->qty_kind, 'notes' => $l->notes,
                'product_id' => $l->product_id, 'product_unit_id' => $l->product_unit_id, 'qty' => $neg($l->qty), 'base_qty' => $neg($l->base_qty),
                'unit_price' => $l->unit_price, 'discount_amount' => $neg($l->discount_amount), 'line_total' => $neg($l->line_total),
                'allocated_discount' => $neg($l->allocated_discount), 'tax_amount' => $neg($l->tax_amount), 'base_unit_cost' => $l->base_unit_cost,
            ])->all());
            $this->writer->auditDocument('purchase_invoices', (string) $newId, 'REVERSE', null, $this->snapshot($newId));

            return $newId;
        });
    }

    /** What was paid on the invoice (payment allocations). */
    public function paid(int $id): string
    {
        return Decimal::toString((string) (DB::table('payable_payment_allocations')->where('purchase_invoice_id', $id)->sum('amount') ?: '0'));
    }

    /**
     * Products whose purchase cost per base unit changed with this posted invoice, against the previous posted invoice
     * of that product (any supplier), with the current selling price of the base unit and the margin. Nothing changes.
     *
     * @return list<array{product_id: string, sku: string, name: string, base_unit: string, base_unit_id: string,
     *     old_cost: ?string, new_cost: string, change_pct: ?string, price: ?string, margin_pct: ?string, old_margin_pct: ?string,
     *     suggested_price: ?string}>
     */
    public function priceChanges(int $id): array
    {
        $invoice = $this->lock($id, false);
        $lines = DB::table('purchase_invoice_lines')->where('purchase_invoice_id', $id)
            ->groupBy('product_id')->selectRaw('product_id, SUM(base_qty) AS qty, SUM(base_unit_cost * base_qty) AS net')->get();
        $result = [];
        foreach ($lines as $line) {
            if (Decimal::of((string) $line->qty)->isZero()) {
                continue;
            }
            $new = Decimal::of((string) $line->net)->dividedBy(Decimal::of((string) $line->qty), Decimal::SCALE, RoundingMode::HalfUp);
            $previous = DB::table('purchase_invoice_lines as l')->join('purchase_invoices as i', 'i.id', '=', 'l.purchase_invoice_id')
                ->where('l.product_id', $line->product_id)->where('i.status', self::POSTED)->whereNull('i.reverses_id')
                ->whereNotExists(fn ($q) => $q->from('purchase_invoices as r')->whereColumn('r.reverses_id', 'i.id'))
                ->where('i.id', '!=', $id)->where('i.posted_at', '<=', $invoice['posted_at'] ?? $this->now())
                ->orderByDesc('i.posted_at')->orderByDesc('i.id')->value('l.base_unit_cost');
            if ($previous !== null && Decimal::compare((string) $previous, $new) === 0) {
                continue;
            }
            $product = DB::table('products as p')->join('units as u', 'u.id', '=', 'p.base_unit_id')
                ->join('product_units as pu', fn ($j) => $j->on('pu.product_id', '=', 'p.id')->on('pu.unit_id', '=', 'p.base_unit_id'))
                ->where('p.id', $line->product_id)->first(['p.id', 'p.sku', 'p.name', 'u.code', 'pu.id as base_unit_id']);
            if ($product === null) {
                continue;
            }
            $price = DB::table('prices')->where('product_unit_id', $product->base_unit_id)->whereNull('branch_id')->whereNull('deleted_at')
                ->where('min_qty', '1.0000')->where('effective_from', '<=', $this->now())
                ->orderByDesc('effective_from')->value('price');
            $margin = fn (?string $p, BigDecimal|string|null $cost) => $p === null || $cost === null || Decimal::of($p)->isZero() ? null
                : Decimal::toString(Decimal::of($p)->minus(Decimal::of($cost))->multipliedBy(100)->dividedBy(Decimal::of($p), 2, RoundingMode::HalfUp), 2);
            $priceText = $price === null ? null : Decimal::toString((string) $price);
            $oldMargin = $margin($priceText, $previous === null ? null : (string) $previous);
            // Suggestion: keep the old margin on the new cost, rounded up to a hundred rupiah.
            $suggested = $oldMargin === null || Decimal::compare($oldMargin, '100') >= 0 ? null
                : Decimal::toString($new->multipliedBy(100)->dividedBy(Decimal::of('100')->minus(Decimal::of($oldMargin)), 4, RoundingMode::HalfUp)
                    ->dividedBy(100, 0, RoundingMode::Up)->multipliedBy(100));
            $result[] = [
                'product_id' => (string) $product->id, 'sku' => (string) $product->sku, 'name' => (string) $product->name,
                'base_unit' => (string) $product->code, 'base_unit_id' => (string) $product->base_unit_id,
                'old_cost' => $previous === null ? null : Decimal::toString((string) $previous), 'new_cost' => Decimal::toString($new),
                'change_pct' => $previous === null || Decimal::of((string) $previous)->isZero() ? null
                    : Decimal::toString($new->minus(Decimal::of((string) $previous))->multipliedBy(100)->dividedBy(Decimal::of((string) $previous), 2, RoundingMode::HalfUp), 2),
                'price' => $priceText, 'margin_pct' => $margin($priceText, $new), 'old_margin_pct' => $oldMargin, 'suggested_price' => $suggested,
            ];
        }

        return $result;
    }

    /**
     * @param  array{discount_amount: string, deduction_amount: string, tax_pct: string, supplier_id: string}  $header
     * @param  list<array{goods_receipt_line_id: string, kind: string, qty: string, unit_price: string, discount_amount: string, notes: ?string}>  $lines
     * @return array{0: array<string, mixed>, 1: list<array<string, mixed>>, 2: ?string, 3: bool}
     */
    private function compute(array $header, array $lines, ?int $exceptId): array
    {
        if ($lines === []) {
            throw ValidationException::withMessages(['lines' => 'Pilih minimal satu baris penerimaan.']);
        }
        $open = collect($this->uninvoiced($header['supplier_id'], $exceptId, array_values(array_unique(array_column($lines, 'goods_receipt_line_id')))))
            ->keyBy('key');
        $used = [];
        foreach ($lines as $i => $line) {
            $key = $line['goods_receipt_line_id'].':'.$line['kind'];
            $row = $open[$key] ?? null;
            if ($row === null) {
                throw ValidationException::withMessages(["lines.{$i}.qty" => $line['kind'] === self::DAMAGED_KIND
                    ? 'Tidak ada qty rusak yang belum difakturkan di baris penerimaan ini.'
                    : 'Baris penerimaan ini bukan milik supplier ini atau sudah difakturkan.']);
            }
            if ($line['kind'] === self::DAMAGED_KIND && trim((string) $line['notes']) === '') {
                throw ValidationException::withMessages(["lines.{$i}.notes" => 'Barang rusak ikut difakturkan: keterangan wajib diisi.']);
            }
            $used[$key] = Decimal::add($used[$key] ?? '0', Decimal::of($line['qty'])->multipliedBy(Decimal::of($row['conversion'])));
            if (Decimal::compare($used[$key], $row['remaining_base_qty']) > 0) {
                throw ValidationException::withMessages(["lines.{$i}.qty" => "Qty melebihi yang belum difakturkan ({$row['remaining_qty']} {$row['unit_code']})."]);
            }
        }
        $taxInCost = ! self::isPkp();
        try {
            $computed = InvoiceCalculator::calculate(
                array_map(fn (array $l) => ['qty' => $l['qty'], 'conversion' => $open[$l['goods_receipt_line_id'].':'.$l['kind']]['conversion'],
                    'unit_price' => $l['unit_price'], 'discount_amount' => $l['discount_amount']], $lines),
                $header['discount_amount'], $header['deduction_amount'], $header['tax_pct'], $this->currencyDecimals(), $taxInCost);
        } catch (InvalidArgumentException $e) {
            throw ValidationException::withMessages(['lines' => $e->getMessage()]);
        }
        $rows = [];
        foreach ($lines as $i => $line) {
            $source = $open[$line['goods_receipt_line_id'].':'.$line['kind']];
            $c = $computed['lines'][$i];
            $notes = trim((string) $line['notes']);
            $rows[] = ['line_no' => $i + 1, 'goods_receipt_line_id' => $line['goods_receipt_line_id'], 'qty_kind' => $line['kind'],
                'product_id' => $source['product_id'], 'product_unit_id' => $source['product_unit_id'], 'qty' => $c['qty'],
                'base_qty' => $c['base_qty'], 'unit_price' => $c['unit_price'], 'discount_amount' => $c['discount_amount'],
                'line_total' => $c['line_total'], 'allocated_discount' => $c['allocated_discount'], 'tax_amount' => $c['tax_amount'],
                'base_unit_cost' => $c['base_unit_cost'], 'notes' => $notes === '' ? null : $notes];
        }
        $orders = DB::table('goods_receipt_lines as l')->join('goods_receipts as r', 'r.id', '=', 'l.goods_receipt_id')
            ->whereIn('l.id', array_column($lines, 'goods_receipt_line_id'))->distinct()->pluck('r.purchase_order_id')->all();

        return [$computed, $rows, count($orders) === 1 && $orders[0] !== null ? (string) $orders[0] : null, $taxInCost];
    }

    /** Setting tax.pkp (global): true = PKP, PPN on purchases is input tax; missing/false = PPN is part of the cost. */
    public static function isPkp(): bool
    {
        $value = Settings::json('tax.pkp');

        return $value === true || $value === 1 || $value === '1' || $value === 'true';
    }

    private function defaultDue(string $supplierId, string $invoiceDate): ?string
    {
        $days = DB::table('contacts')->where('id', $supplierId)->value('payment_term_days');

        return $days === null ? null : CarbonImmutable::createFromFormat('!Y-m-d', $invoiceDate)?->addDays((int) $days)->format('Y-m-d');
    }

    private function currencyDecimals(): int
    {
        $value = Settings::json('currency.decimals');

        return is_int($value) ? $value : 0;
    }

    /** @return array<string, mixed> */
    private function lock(int $id, bool $forUpdate = true): array
    {
        $row = DB::table('purchase_invoices')->where('id', $id)->when($forUpdate, fn ($q) => $q->lockForUpdate())->first();
        abort_if($row === null, 404);

        return (array) $row;
    }

    /** @return array<string, mixed> */
    private function snapshot(int $id): array
    {
        return (array) DB::table('purchase_invoices')->where('id', $id)->first()
            + ['lines' => DB::table('purchase_invoice_lines')->where('purchase_invoice_id', $id)->orderBy('line_no')->get()->map(fn ($l) => (array) $l)->all()];
    }

    private function now(): string
    {
        return CarbonImmutable::now('UTC')->format('Y-m-d H:i:s.v');
    }
}
