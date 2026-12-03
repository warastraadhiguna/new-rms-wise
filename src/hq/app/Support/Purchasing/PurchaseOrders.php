<?php

namespace App\Support\Purchasing;

use App\Support\Decimal;
use App\Support\Documents\DocumentNumbers;
use App\Support\MasterData\MasterDataWriter;
use Brick\Math\RoundingMode;
use Carbon\CarbonImmutable;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Str;
use Illuminate\Validation\ValidationException;

/**
 * Purchase orders (HQ document, Part B): DRAFT (HQ only, editable) -> SENT (pulled by the target node, locked) ->
 * CLOSED (by HQ, with a reason when not complete) | CANCELLED (a draft, or a sent PO nothing has been received against).
 *
 * Sending and closing take a global version (MasterDataWriter::takeVersion) for the header and one per line, so the
 * target node pulls the PO with the master data. The received quantity is never stored on the PO: it is the sum of the
 * goods_receipt_lines the node pushed (good + damaged, in base units).
 */
final class PurchaseOrders
{
    public const DRAFT = 'DRAFT';

    public const SENT = 'SENT';

    public const CLOSED = 'CLOSED';

    public const CANCELLED = 'CANCELLED';

    public const STATUS_LABELS = [self::DRAFT => 'Draft', self::SENT => 'Terkirim', self::CLOSED => 'Ditutup', self::CANCELLED => 'Batal'];

    public function __construct(private readonly MasterDataWriter $writer) {}

    /**
     * Creates or replaces a draft. Lines: product unit, qty (> 0) and price (>= 0) in that unit.
     *
     * @param  array{supplier_id: string, sales_rep_id: ?string, target_node_id: string, order_date: string,
     *     expected_date: ?string, notes: ?string}  $header
     * @param  list<array{product_unit_id: string, qty: string, unit_price: string}>  $lines
     */
    public function saveDraft(?string $id, array $header, array $lines, string $userId): string
    {
        if ($lines === []) {
            throw ValidationException::withMessages(['lines' => 'PO harus berisi minimal satu barang.']);
        }
        $units = DB::table('product_units as pu')->join('products as p', 'p.id', '=', 'pu.product_id')
            ->whereIn('pu.id', array_column($lines, 'product_unit_id'))
            ->whereNull('pu.deleted_at')->whereNull('p.deleted_at')
            ->get(['pu.id', 'pu.product_id', 'pu.conversion'])->keyBy('id');
        foreach ($lines as $i => $line) {
            if (! $units->has($line['product_unit_id'])) {
                throw ValidationException::withMessages(["lines.{$i}.product_unit_id" => 'Barang atau satuan tidak ditemukan.']);
            }
        }

        return DB::transaction(function () use ($id, $header, $lines, $units, $userId) {
            $now = CarbonImmutable::now('UTC')->format('Y-m-d H:i:s.v');
            $old = null;
            if ($id === null) {
                $id = Str::uuid7()->toString();
                DB::table('purchase_orders')->insert($header + [
                    'id' => $id, 'number' => DocumentNumbers::next(DocumentNumbers::PURCHASE_ORDER), 'status' => self::DRAFT,
                    'created_by' => $userId, 'created_at' => $now, 'updated_at' => $now,
                ]);
            } else {
                $old = $this->lock($id);
                if ($old['status'] !== self::DRAFT) {
                    throw ValidationException::withMessages(['status' => 'PO yang sudah dikirim tidak bisa diubah.']);
                }
                DB::table('purchase_orders')->where('id', $id)->update($header + ['updated_at' => $now]);
                // A draft never left HQ and nothing refers to its lines yet: they are replaced.
                DB::table('purchase_order_lines')->where('purchase_order_id', $id)->delete();
            }
            $rows = [];
            foreach ($lines as $i => $line) {
                $unit = $units[$line['product_unit_id']];
                $rows[] = [
                    'id' => Str::uuid7()->toString(), 'purchase_order_id' => $id, 'line_no' => $i + 1,
                    'product_id' => $unit->product_id, 'product_unit_id' => $unit->id,
                    'qty' => Decimal::toString($line['qty']), 'conversion' => Decimal::toString((string) $unit->conversion),
                    'unit_price' => Decimal::toString($line['unit_price']),
                ];
            }
            DB::table('purchase_order_lines')->insert($rows);
            $this->writer->auditDocument('purchase_orders', $id, $old === null ? 'CREATE' : 'UPDATE', $old, $this->snapshot($id));

            return $id;
        });
    }

    /** DRAFT -> SENT: from now on the target node pulls it (header and lines get new versions) and it is locked. */
    public function send(string $id, string $userId): void
    {
        DB::transaction(function () use ($id, $userId) {
            $old = $this->lock($id);
            if ($old['status'] !== self::DRAFT) {
                throw ValidationException::withMessages(['status' => 'Hanya PO draft yang bisa dikirim.']);
            }
            DB::table('purchase_orders')->where('id', $id)->update([
                'status' => self::SENT, 'sent_at' => $this->now(), 'sent_by' => $userId, 'updated_at' => $this->now(),
                'version' => $this->writer->takeVersion(),
            ]);
            foreach (DB::table('purchase_order_lines')->where('purchase_order_id', $id)->orderBy('line_no')->pluck('id') as $line) {
                DB::table('purchase_order_lines')->where('id', $line)->update(['version' => $this->writer->takeVersion()]);
            }
            $this->writer->auditDocument('purchase_orders', $id, 'SEND', $old, $this->snapshot($id));
        });
    }

    /** SENT -> CLOSED. A reason is required while something is still open. */
    public function close(string $id, string $userId, ?string $reason): void
    {
        DB::transaction(function () use ($id, $userId, $reason) {
            $old = $this->lock($id);
            if ($old['status'] !== self::SENT) {
                throw ValidationException::withMessages(['status' => 'Hanya PO terkirim yang bisa ditutup.']);
            }
            if (! $this->isComplete($id) && ($reason === null || trim($reason) === '')) {
                throw ValidationException::withMessages(['reason' => 'PO belum diterima lengkap: alasan wajib diisi.']);
            }
            $this->finish($id, self::CLOSED, $userId, $reason, $old);
        });
    }

    /** DRAFT or SENT (nothing received yet) -> CANCELLED, with a reason. */
    public function cancel(string $id, string $userId, string $reason): void
    {
        DB::transaction(function () use ($id, $userId, $reason) {
            $old = $this->lock($id);
            if (! in_array($old['status'], [self::DRAFT, self::SENT], true)) {
                throw ValidationException::withMessages(['status' => 'PO ini sudah ditutup atau dibatalkan.']);
            }
            if ($old['status'] === self::SENT && $this->receivedAny($id)) {
                throw ValidationException::withMessages(['status' => 'Sudah ada barang yang diterima: tutup PO, jangan dibatalkan.']);
            }
            $this->finish($id, self::CANCELLED, $userId, $reason, $old);
        });
    }

    /**
     * The PO's lines with what the target node received (pushed goods receipts): ordered, received and remaining in the
     * PO's unit (received = (good + damaged base qty) / conversion; remaining is never below 0, "excess" says how much
     * more than ordered came in).
     *
     * @return list<array{id: string, line_no: int, product_id: string, product_unit_id: string, sku: string, name: string,
     *     unit_code: string, qty: string, conversion: string, unit_price: string, amount: string, received_qty: string,
     *     remaining_qty: string, excess_qty: string, damaged_qty: string}>
     */
    public function lines(string $id): array
    {
        $received = DB::table('goods_receipt_lines')
            ->whereIn('purchase_order_line_id', DB::table('purchase_order_lines')->where('purchase_order_id', $id)->select('id'))
            ->groupBy('purchase_order_line_id')
            ->selectRaw('purchase_order_line_id AS id, SUM(base_qty + damaged_base_qty) AS received, SUM(damaged_base_qty) AS damaged')
            ->get()->keyBy('id');

        $result = [];
        foreach (DB::table('purchase_order_lines as l')
            ->join('products as p', 'p.id', '=', 'l.product_id')
            ->join('product_units as pu', 'pu.id', '=', 'l.product_unit_id')
            ->join('units as u', 'u.id', '=', 'pu.unit_id')
            ->where('l.purchase_order_id', $id)->orderBy('l.line_no')
            ->get(['l.id', 'l.line_no', 'l.product_id', 'l.product_unit_id', 'p.sku', 'p.name', 'u.code as unit_code', 'l.qty',
                'l.conversion', 'l.unit_price']) as $line) {
            $conversion = Decimal::of((string) $line->conversion);
            $receivedBase = Decimal::of((string) ($received[$line->id]->received ?? '0'));
            $damagedBase = Decimal::of((string) ($received[$line->id]->damaged ?? '0'));
            $qty = Decimal::of((string) $line->qty);
            $receivedQty = $receivedBase->dividedBy($conversion, Decimal::SCALE, RoundingMode::HalfUp);
            // Compared in base units (as the list's SQL does), shown in the PO's unit.
            $rest = $qty->multipliedBy($conversion)->minus($receivedBase)->dividedBy($conversion, Decimal::SCALE, RoundingMode::HalfUp);
            $result[] = [
                'id' => (string) $line->id, 'line_no' => (int) $line->line_no, 'product_id' => (string) $line->product_id,
                'product_unit_id' => (string) $line->product_unit_id, 'sku' => (string) $line->sku, 'name' => (string) $line->name,
                'unit_code' => (string) $line->unit_code, 'qty' => Decimal::toString($qty), 'conversion' => Decimal::toString($conversion),
                'unit_price' => Decimal::toString((string) $line->unit_price),
                'amount' => Decimal::toString($qty->multipliedBy(Decimal::of((string) $line->unit_price))),
                'received_qty' => Decimal::toString($receivedQty),
                'remaining_qty' => Decimal::toString($rest->isNegative() ? '0' : $rest),
                'excess_qty' => Decimal::toString($rest->isNegative() ? $rest->negated() : '0'),
                'damaged_qty' => Decimal::toString($damagedBase->dividedBy($conversion, Decimal::SCALE, RoundingMode::HalfUp)),
            ];
        }

        return $result;
    }

    /** NONE (nothing received), PARTIAL or COMPLETE (every line received at least as ordered). */
    public function receiveState(string $id): string
    {
        $lines = $this->lines($id);
        $any = false;
        $all = $lines !== [];
        foreach ($lines as $line) {
            $any = $any || Decimal::compare($line['received_qty'], '0') > 0;
            $all = $all && Decimal::compare($line['remaining_qty'], '0') === 0;
        }

        return $all ? 'COMPLETE' : ($any ? 'PARTIAL' : 'NONE');
    }

    public function isComplete(string $id): bool
    {
        return $this->receiveState($id) === 'COMPLETE';
    }

    /**
     * The supplier's last purchase price for this product unit: the unit price of its newest POSTED invoice line (not a
     * reversal, not reversed); without one, the newest line of a non-cancelled PO of that supplier; else null.
     */
    public function lastPrice(string $supplierId, string $productUnitId, ?string $exceptOrderId = null): ?string
    {
        // The price actually invoiced wins: the newest POSTED invoice of the supplier (not a reversal, not reversed).
        $invoiced = DB::table('purchase_invoice_lines as l')
            ->join('purchase_invoices as i', 'i.id', '=', 'l.purchase_invoice_id')
            ->where('i.supplier_id', $supplierId)->where('l.product_unit_id', $productUnitId)
            ->where('i.status', PurchaseInvoices::POSTED)->whereNull('i.reverses_id')
            ->whereNotExists(fn ($q) => $q->from('purchase_invoices as r')->whereColumn('r.reverses_id', 'i.id'))
            ->orderByDesc('i.posted_at')->orderByDesc('i.id')->orderByDesc('l.line_no')
            ->value('l.unit_price');
        if ($invoiced !== null) {
            return Decimal::toString((string) $invoiced);
        }

        $price = DB::table('purchase_order_lines as l')
            ->join('purchase_orders as o', 'o.id', '=', 'l.purchase_order_id')
            ->where('o.supplier_id', $supplierId)->where('l.product_unit_id', $productUnitId)
            ->where('o.status', '!=', self::CANCELLED)
            ->when($exceptOrderId !== null, fn ($q) => $q->where('o.id', '!=', $exceptOrderId))
            ->orderByDesc('o.order_date')->orderByDesc('o.created_at')->orderByDesc('l.line_no')
            ->value('l.unit_price');

        return $price === null ? null : Decimal::toString((string) $price);
    }

    private function receivedAny(string $id): bool
    {
        return DB::table('goods_receipt_lines as l')
            ->join('purchase_order_lines as pol', 'pol.id', '=', 'l.purchase_order_line_id')
            ->where('pol.purchase_order_id', $id)->exists()
            || DB::table('goods_receipts')->where('purchase_order_id', $id)->exists();
    }

    /** @param array<string, mixed> $old */
    private function finish(string $id, string $status, string $userId, ?string $reason, array $old): void
    {
        $values = ['status' => $status, 'closed_at' => $this->now(), 'closed_by' => $userId,
            'close_reason' => $reason === null || trim($reason) === '' ? null : trim($reason), 'updated_at' => $this->now()];
        // A draft was never pulled: no version needed. A sent PO tells its node it is no longer open.
        if ($old['sent_at'] !== null) {
            $values['version'] = $this->writer->takeVersion();
        }
        DB::table('purchase_orders')->where('id', $id)->update($values);
        $this->writer->auditDocument('purchase_orders', $id, $status === self::CLOSED ? 'CLOSE' : 'CANCEL', $old, $this->snapshot($id));
    }

    /** @return array<string, mixed> */
    private function lock(string $id): array
    {
        $row = DB::table('purchase_orders')->where('id', $id)->lockForUpdate()->first();
        abort_if($row === null, 404);

        return (array) $row;
    }

    /** @return array<string, mixed> header plus lines, for the audit log */
    private function snapshot(string $id): array
    {
        return (array) DB::table('purchase_orders')->where('id', $id)->first()
            + ['lines' => DB::table('purchase_order_lines')->where('purchase_order_id', $id)->orderBy('line_no')->get()->map(fn ($l) => (array) $l)->all()];
    }

    private function now(): string
    {
        return CarbonImmutable::now('UTC')->format('Y-m-d H:i:s.v');
    }
}
