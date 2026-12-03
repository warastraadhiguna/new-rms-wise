<?php

namespace App\Support\Purchasing;

use App\Support\Decimal;
use App\Support\Documents\DocumentNumbers;
use App\Support\MasterData\MasterDataWriter;
use Brick\Math\BigDecimal;
use Carbon\CarbonImmutable;
use Illuminate\Database\Query\Builder;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\ValidationException;
use stdClass;

/**
 * Hutang: what HQ owes suppliers from posted invoices. Outstanding = total - payments allocated; an invoice that was
 * reversed and its reversal owe nothing. One payment (number BH) can settle several invoices of one supplier; each
 * allocation is at most what the invoice still owes. Due state by the display timezone's today: OVERDUE (due date
 * passed), DUE_SOON (within 7 days), OPEN.
 */
final class Payables
{
    public const SOON_DAYS = 7;

    public function __construct(private readonly MasterDataWriter $writer) {}

    /** SQL for the invoices that can owe something: posted, not reversed, not a reversal. */
    private function owing(): Builder
    {
        return DB::table('purchase_invoices as i')
            ->where('i.status', PurchaseInvoices::POSTED)->whereNull('i.reverses_id')
            ->whereNotExists(fn ($q) => $q->from('purchase_invoices as r')->whereColumn('r.reverses_id', 'i.id'))
            ->leftJoinSub(DB::table('payable_payment_allocations')->groupBy('purchase_invoice_id')
                ->selectRaw('purchase_invoice_id, SUM(amount) AS paid'), 'p', 'p.purchase_invoice_id', '=', 'i.id');
    }

    public static function today(): string
    {
        return CarbonImmutable::now((string) config('pos.display_timezone'))->format('Y-m-d');
    }

    public static function dueState(?string $due, string $today): string
    {
        if ($due === null) {
            return 'OPEN';
        }
        if ($due < $today) {
            return 'OVERDUE';
        }

        return $due <= CarbonImmutable::createFromFormat('!Y-m-d', $today)?->addDays(self::SOON_DAYS)->format('Y-m-d') ? 'DUE_SOON' : 'OPEN';
    }

    /**
     * Per supplier with something outstanding: total, paid, outstanding, nearest due date, overdue amount.
     *
     * @return list<array{supplier_id: string, code: string, name: string, invoice_count: int, total: string, paid: string,
     *     outstanding: string, overdue: string, next_due: ?string, due_state: string}>
     */
    public function summary(?string $q = null): array
    {
        $today = self::today();
        $rows = $this->owing()->join('contacts as s', 's.id', '=', 'i.supplier_id')
            ->whereRaw('i.total - COALESCE(p.paid, 0) <> 0')
            ->when($q !== null && $q !== '', fn ($w) => $w->where('s.name', 'like', "%{$q}%"))
            ->groupBy('s.id', 's.code', 's.name')
            ->orderBy('s.name')
            ->get(['s.id', 's.code', 's.name'])
            ->all();
        $result = [];
        foreach ($rows as $s) {
            $invoices = $this->invoices((string) $s->id, true);
            $total = BigDecimal::zero();
            $paid = BigDecimal::zero();
            $overdue = BigDecimal::zero();
            $next = null;
            foreach ($invoices as $inv) {
                $total = $total->plus(Decimal::of($inv['total']));
                $paid = $paid->plus(Decimal::of($inv['paid']));
                if ($inv['due_state'] === 'OVERDUE') {
                    $overdue = $overdue->plus(Decimal::of($inv['outstanding']));
                }
                if ($inv['due_date'] !== null && ($next === null || $inv['due_date'] < $next)) {
                    $next = $inv['due_date'];
                }
            }
            $result[] = ['supplier_id' => (string) $s->id, 'code' => (string) $s->code, 'name' => (string) $s->name,
                'invoice_count' => count($invoices), 'total' => Decimal::toString($total), 'paid' => Decimal::toString($paid),
                'outstanding' => Decimal::toString($total->minus($paid)), 'overdue' => Decimal::toString($overdue),
                'next_due' => $next, 'due_state' => self::dueState($next, $today)];
        }

        return $result;
    }

    /**
     * The supplier's posted invoices (open ones only, or all), oldest due first.
     *
     * @return list<array{id: int, number: string, supplier_invoice_no: ?string, invoice_date: string, due_date: ?string,
     *     total: string, paid: string, outstanding: string, due_state: string}>
     */
    public function invoices(string $supplierId, bool $openOnly): array
    {
        $today = self::today();

        return array_values($this->owing()->where('i.supplier_id', $supplierId)
            ->when($openOnly, fn ($q) => $q->whereRaw('i.total - COALESCE(p.paid, 0) <> 0'))
            ->orderByRaw('i.due_date IS NULL, i.due_date')->orderBy('i.invoice_date')->orderBy('i.id')
            ->get(['i.id', 'i.number', 'i.supplier_invoice_no', 'i.invoice_date', 'i.due_date', 'i.total', 'p.paid'])
            ->map(function (object $i) use ($today) {
                $paid = Decimal::of((string) ($i->paid ?? '0'));
                $outstanding = Decimal::of((string) $i->total)->minus($paid);

                return ['id' => (int) $i->id, 'number' => (string) $i->number, 'supplier_invoice_no' => $i->supplier_invoice_no === null ? null : (string) $i->supplier_invoice_no,
                    'invoice_date' => (string) $i->invoice_date, 'due_date' => $i->due_date === null ? null : (string) $i->due_date,
                    'total' => Decimal::toString((string) $i->total), 'paid' => Decimal::toString($paid), 'outstanding' => Decimal::toString($outstanding),
                    'due_state' => $outstanding->isZero() ? 'PAID' : self::dueState($i->due_date === null ? null : (string) $i->due_date, $today)];
            })->all());
    }

    /**
     * Records one payment over several invoices of the supplier.
     *
     * @param  array{supplier_id: string, paid_date: string, payment_method_id: string, reference: ?string, notes: ?string}  $header
     * @param  array<int, string>  $allocations  invoice id => amount (> 0)
     */
    public function pay(array $header, array $allocations, string $userId): int
    {
        $allocations = array_filter($allocations, fn (string $a) => Decimal::compare($a, '0') !== 0);
        if ($allocations === []) {
            throw ValidationException::withMessages(['allocations' => 'Isi jumlah bayar minimal untuk satu faktur.']);
        }

        return DB::transaction(function () use ($header, $allocations, $userId) {
            DB::table('purchase_invoices')->whereIn('id', array_keys($allocations))->lockForUpdate()->get(['id']);
            $open = collect($this->invoices($header['supplier_id'], true))->keyBy('id');
            $sum = BigDecimal::zero();
            foreach ($allocations as $invoiceId => $amount) {
                $invoice = $open[$invoiceId] ?? null;
                if ($invoice === null) {
                    throw ValidationException::withMessages(["allocations.{$invoiceId}" => 'Faktur ini bukan hutang terbuka supplier ini.']);
                }
                if (Decimal::compare($amount, '0') < 0 || Decimal::compare($amount, $invoice['outstanding']) > 0) {
                    throw ValidationException::withMessages(["allocations.{$invoiceId}" => "Bayar {$invoice['number']} maksimal sisa hutangnya."]);
                }
                $sum = $sum->plus(Decimal::of($amount));
            }
            $id = (int) DB::table('payable_payments')->insertGetId([
                'number' => DocumentNumbers::next(DocumentNumbers::PAYABLE_PAYMENT), 'supplier_id' => $header['supplier_id'],
                'paid_date' => $header['paid_date'], 'payment_method_id' => $header['payment_method_id'], 'amount' => Decimal::toString($sum),
                'reference' => $header['reference'], 'notes' => $header['notes'], 'created_by' => $userId,
                'created_at' => CarbonImmutable::now('UTC')->format('Y-m-d H:i:s.v'),
            ]);
            DB::table('payable_payment_allocations')->insert(array_map(
                fn (int $invoiceId, string $amount) => ['payable_payment_id' => $id, 'purchase_invoice_id' => $invoiceId, 'amount' => Decimal::toString($amount)],
                array_keys($allocations), array_values($allocations)));
            $this->writer->auditDocument('payable_payments', (string) $id, 'CREATE', null,
                (array) DB::table('payable_payments')->where('id', $id)->first() + ['allocations' => $allocations]);

            return $id;
        });
    }

    /**
     * Riwayat angsuran: the supplier's payments with what each paid on which invoice, newest first. A void is listed as
     * its own (negative) row; the voided payment says by which.
     *
     * @return list<array{id: int, number: string, paid_date: string, method: string, amount: string, reference: ?string,
     *     notes: ?string, created_by_name: ?string, reverses_number: ?string, voided_by_number: ?string,
     *     allocations: list<array{invoice_id: int, invoice_number: string, amount: string}>}>
     */
    public function history(string $supplierId): array
    {
        $payments = DB::table('payable_payments as pp')->join('payment_methods as m', 'm.id', '=', 'pp.payment_method_id')
            ->leftJoin('users as u', 'u.id', '=', 'pp.created_by')
            ->leftJoin('payable_payments as src', 'src.id', '=', 'pp.reverses_id')
            ->leftJoin('payable_payments as v', 'v.reverses_id', '=', 'pp.id')
            ->where('pp.supplier_id', $supplierId)->orderByDesc('pp.paid_date')->orderByDesc('pp.id')->limit(200)
            ->get(['pp.id', 'pp.number', 'pp.paid_date', 'm.name as method', 'pp.amount', 'pp.reference', 'pp.notes', 'u.full_name',
                'src.number as reverses_number', 'v.number as voided_by_number']);
        $allocations = DB::table('payable_payment_allocations as a')->join('purchase_invoices as i', 'i.id', '=', 'a.purchase_invoice_id')
            ->whereIn('a.payable_payment_id', $payments->pluck('id'))->orderBy('i.number')
            ->get(['a.payable_payment_id', 'i.id', 'i.number', 'a.amount'])->groupBy('payable_payment_id');

        return array_values($payments->map(fn (stdClass $p) => [
            'id' => (int) $p->id, 'number' => (string) $p->number, 'paid_date' => (string) $p->paid_date, 'method' => (string) $p->method,
            'amount' => Decimal::toString((string) $p->amount), 'reference' => $p->reference === null ? null : (string) $p->reference,
            'notes' => $p->notes === null ? null : (string) $p->notes, 'created_by_name' => $p->full_name === null ? null : (string) $p->full_name,
            'reverses_number' => $p->reverses_number === null ? null : (string) $p->reverses_number,
            'voided_by_number' => $p->voided_by_number === null ? null : (string) $p->voided_by_number,
            'allocations' => array_values(($allocations[$p->id] ?? collect())->map(fn (stdClass $a) => [
                'invoice_id' => (int) $a->id, 'invoice_number' => (string) $a->number, 'amount' => Decimal::toString((string) $a->amount),
            ])->all()),
        ])->all());
    }

    /**
     * "Batalkan pembayaran" (payable.void): a reversing payment with the negated amount and allocations (number BH,
     * reverses_id = the original, today), once per payment, never of a void. The invoices owe again what it paid, so a
     * fully unpaid invoice can be reversed again. Audit action VOID.
     */
    public function void(string $supplierId, int $paymentId, string $userId, string $reason): int
    {
        return DB::transaction(function () use ($supplierId, $paymentId, $userId, $reason) {
            $payment = DB::table('payable_payments')->where('id', $paymentId)->where('supplier_id', $supplierId)->lockForUpdate()->first();
            abort_if($payment === null, 404);
            if ($payment->reverses_id !== null) {
                throw ValidationException::withMessages(['void' => 'Ini sudah dokumen pembatalan.']);
            }
            if (DB::table('payable_payments')->where('reverses_id', $paymentId)->exists()) {
                throw ValidationException::withMessages(['void' => 'Pembayaran ini sudah dibatalkan.']);
            }
            $neg = fn (mixed $v) => Decimal::toString(Decimal::of((string) $v)->negated());
            $id = (int) DB::table('payable_payments')->insertGetId([
                'number' => DocumentNumbers::next(DocumentNumbers::PAYABLE_PAYMENT), 'supplier_id' => $supplierId, 'paid_date' => self::today(),
                'payment_method_id' => $payment->payment_method_id, 'amount' => $neg($payment->amount), 'reference' => $payment->reference,
                'notes' => 'Batal '.$payment->number.': '.trim($reason), 'reverses_id' => $paymentId, 'created_by' => $userId,
                'created_at' => CarbonImmutable::now('UTC')->format('Y-m-d H:i:s.v'),
            ]);
            $allocations = DB::table('payable_payment_allocations')->where('payable_payment_id', $paymentId)->get();
            DB::table('payable_payment_allocations')->insert($allocations->map(fn (stdClass $a) => [
                'payable_payment_id' => $id, 'purchase_invoice_id' => $a->purchase_invoice_id, 'amount' => $neg($a->amount),
            ])->all());
            $this->writer->auditDocument('payable_payments', (string) $paymentId, 'VOID', (array) $payment,
                (array) DB::table('payable_payments')->where('id', $id)->first() + ['reason' => trim($reason)]);

            return $id;
        });
    }

    /**
     * Dashboard: outstanding that is overdue, and outstanding due within the next 7 days.
     *
     * @return array{overdue_count: int, overdue_amount: string, soon_count: int, soon_amount: string}
     */
    public function dueSoon(): array
    {
        $today = self::today();
        $limit = CarbonImmutable::createFromFormat('!Y-m-d', $today)?->addDays(self::SOON_DAYS)->format('Y-m-d');
        $rows = $this->owing()->whereRaw('i.total - COALESCE(p.paid, 0) > 0')->whereNotNull('i.due_date')->where('i.due_date', '<=', $limit)
            ->get(['i.due_date', 'i.total', 'p.paid']);
        $result = ['overdue_count' => 0, 'overdue_amount' => BigDecimal::zero(), 'soon_count' => 0, 'soon_amount' => BigDecimal::zero()];
        foreach ($rows as $r) {
            $left = Decimal::of((string) $r->total)->minus(Decimal::of((string) ($r->paid ?? '0')));
            $key = (string) $r->due_date < $today ? 'overdue' : 'soon';
            $result["{$key}_count"]++;
            $result["{$key}_amount"] = $result["{$key}_amount"]->plus($left);
        }

        return ['overdue_count' => $result['overdue_count'], 'overdue_amount' => Decimal::toString($result['overdue_amount']),
            'soon_count' => $result['soon_count'], 'soon_amount' => Decimal::toString($result['soon_amount'])];
    }
}
