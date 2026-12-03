<?php

namespace App\Http\Controllers\Purchasing;

use App\Http\Controllers\Controller;
use App\Support\Purchasing\Payables;
use Illuminate\Http\RedirectResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Gate;
use Illuminate\Validation\Rule;
use Inertia\Inertia;
use Inertia\Response;

/** Pembelian -> Hutang (purchase.view to read; payable.manage to record payments). */
class PayableController extends Controller
{
    public function index(Request $request, Payables $payables): Response
    {
        $q = trim((string) $request->query('q', ''));

        return Inertia::render('purchasing/payables', [
            'q' => $q,
            'suppliers' => $payables->summary($q),
            'due' => $payables->dueSoon(),
            'today' => Payables::today(),
        ]);
    }

    public function show(Request $request, string $supplier, Payables $payables): Response
    {
        $row = DB::table('contacts')->where('id', $supplier)->where('is_supplier', true)->first(['id', 'code', 'name', 'payment_term_days', 'bank_account']);
        abort_if($row === null, 404);
        $all = $request->boolean('all');

        return Inertia::render('purchasing/payable', [
            'supplier' => (array) $row,
            'all' => $all,
            'invoices' => $payables->invoices($supplier, ! $all),
            'history' => $payables->history($supplier),
            'methods' => DB::table('payment_methods')->whereNull('deleted_at')->where('is_active', true)
                ->whereIn('code', ['CASH', 'TRANSFER', 'DEBIT', 'QRIS'])->orderBy('name')->get(['id', 'code', 'name']),
            'today' => Payables::today(),
            'canPay' => Gate::allows('payable.manage'),
            'canVoid' => Gate::allows('payable.void'),
        ]);
    }

    public function pay(Request $request, string $supplier, Payables $payables): RedirectResponse
    {
        abort_unless(DB::table('contacts')->where('id', $supplier)->where('is_supplier', true)->exists(), 404);
        $data = $request->validate([
            'paid_date' => ['required', 'date_format:Y-m-d'],
            'payment_method_id' => ['required', 'string', Rule::exists('payment_methods', 'id')->whereNull('deleted_at')],
            'reference' => ['nullable', 'string', 'max:200'],
            'notes' => ['nullable', 'string', 'max:2000'],
            'allocations' => ['required', 'array', 'min:1'],
            'allocations.*' => ['nullable', 'string', 'regex:/^\d{1,14}(\.\d{1,4})?$/'],
        ], ['allocations.required' => 'Isi jumlah bayar minimal untuk satu faktur.', 'allocations.*.regex' => 'Jumlah tidak valid.']);
        $allocations = [];
        foreach ($data['allocations'] as $invoice => $amount) {
            if (is_string($amount) && $amount !== '') {
                $allocations[(int) $invoice] = $amount;
            }
        }
        $text = fn (mixed $v): ?string => trim((string) $v) === '' ? null : trim((string) $v);
        $payables->pay([
            'supplier_id' => $supplier, 'paid_date' => (string) $data['paid_date'], 'payment_method_id' => (string) $data['payment_method_id'],
            'reference' => $text($data['reference'] ?? null), 'notes' => $text($data['notes'] ?? null),
        ], $allocations, (string) $request->user()?->getAuthIdentifier());

        return $this->saved('Pembayaran hutang disimpan.');
    }

    /** "Batalkan" a payment (payable.void): a reversing document, reason required. */
    public function void(Request $request, string $supplier, int $payment, Payables $payables): RedirectResponse
    {
        $data = $request->validate(['reason' => ['required', 'string', 'min:3', 'max:300']], ['reason.required' => 'Alasan wajib diisi.']);
        $payables->void($supplier, $payment, (string) $request->user()?->getAuthIdentifier(), (string) $data['reason']);

        return $this->saved('Pembayaran dibatalkan; hutang fakturnya terbuka lagi.');
    }
}
