<?php

use App\Models\User;
use App\Support\Catalog\ProductCatalog;
use App\Support\MasterData\MasterDataWriter;
use App\Support\Purchasing\Payables;
use App\Support\Purchasing\PurchaseInvoices;
use Carbon\CarbonImmutable;
use Illuminate\Support\Facades\DB;
use Inertia\Testing\AssertableInertia as Assert;

/*
| Tugas 15c: purchase invoices from received goods (partial, damaged, price adjusted, discounts, PPN, base_unit_cost),
| posting and reversing, the price check after posting, payables with one payment over several invoices, and the
| whole chain end to end: PO at HQ -> pulled by the node -> received (node's real payload) -> invoiced -> paid.
*/

function purchaser(array $extra = []): object
{
    return makeUser(array_merge(['hq.access', 'purchase.view', 'purchase.order', 'purchase.invoice', 'payable.manage'], $extra));
}

/** A sent PO received by the node (fixture: line 1 = 6 good, line 2 = 2 good + 1 damaged, all on one PO line of 10 at 1500). */
function receivedPo(object $user, ?object $node = null): array
{
    $node ??= syncNode();
    $refs = sentPoWithRefs($user, $node);
    push($node, [fixtureReceipt($refs)])->assertJsonPath('results.0.status', 'accepted');

    return $refs + ['node_object' => $node];
}

/** Creates a draft invoice through the web: its id. */
function draftInvoice(array $data): int
{
    test()->post('/pembelian/faktur', $data + ['discount_amount' => '0', 'deduction_amount' => '0', 'tax_pct' => '0',
        'invoice_date' => '2026-12-03'])->assertSessionHasNoErrors();

    return (int) DB::table('purchase_invoices')->where('supplier_id', $data['supplier_id'])->max('id');
}

function invoiceLine(array $open, string $qty, ?string $price = null, string $discount = '0'): array
{
    return ['goods_receipt_line_id' => $open['goods_receipt_line_id'], 'qty' => $qty, 'unit_price' => $price ?? $open['unit_price'],
        'discount_amount' => $discount];
}

function openLines(string $supplier): array
{
    return app(PurchaseInvoices::class)->uninvoiced($supplier);
}

it('runs the chain: PO at HQ, pulled by the node, received in part with damage, invoiced in two parts, paid', function () {
    $user = purchaser();
    $this->actingAs(User::findOrFail($user->id));
    $node = syncNode();
    $refs = sentPoWithRefs($user, $node);

    // The node pulls the sent PO (without its price).
    $pulled = pulledRows(pullAll($node), 'purchase_order_lines');
    expect(collect($pulled)->pluck('id'))->toContain($refs['purchase_order_line'])
        ->and(array_key_exists('unit_price', $pulled[0]))->toBeFalse();

    // The node receives 9 of 10 (1 damaged) and pushes the receipt.
    push($node, [fixtureReceipt($refs)])->assertJsonPath('results.0.status', 'accepted');
    expect(poService()->receiveState($refs['purchase_order']))->toBe('PARTIAL');

    // Faktur: the two receipt lines wait, priced from the PO.
    $this->get('/pembelian/faktur/baru?supplier_id='.$refs['supplier'])
        ->assertInertia(fn (Assert $p) => $p->component('purchasing/invoice-form')->has('open', 2)
            ->where('open.0.unit_price', '1500.0000')->where('open.0.remaining_qty', '6.0000')->where('open.1.remaining_qty', '3.0000'));
    [$first, $second] = openLines($refs['supplier']);

    // Partial invoice: 4 of the 6 at an adjusted price, all 3 of line 2 (damaged included), discount 1000, PPN 11%.
    $id = draftInvoice(['supplier_id' => $refs['supplier'], 'supplier_invoice_no' => 'INV-'.uid(), 'discount_amount' => '1000', 'tax_pct' => '11',
        'lines' => [invoiceLine($first, '4', '1600'), invoiceLine($second, '3')]]);
    $invoice = DB::table('purchase_invoices')->where('id', $id)->first();
    // 6400 + 4500 = 10900; - 1000 = 9900; PPN 1089; total 10989
    expect($invoice->status)->toBe('DRAFT')
        ->and($invoice->number)->toMatch('/^HQ-FB-\d{6}-\d{6}$/')
        ->and($invoice->subtotal)->toBe('10900.0000')
        ->and($invoice->tax_amount)->toBe('1089.0000')
        ->and($invoice->total)->toBe('10989.0000')
        ->and($invoice->purchase_order_id)->toBe($refs['purchase_order'])
        ->and($invoice->due_date)->toBe('2027-01-02');                  // 30 days (supplier term)
    $lines = DB::table('purchase_invoice_lines')->where('purchase_invoice_id', $id)->orderBy('line_no')->get();
    // line 1: 6400 - 1000 x 6400/10900 = 5812.8440 / 4; line 2: 4500 - 412.8440 (rest) = 4087.1560 / 3
    expect($lines[0]->allocated_discount)->toBe('587.1560')
        ->and($lines[0]->base_unit_cost)->toBe('1453.2110')
        ->and($lines[1]->allocated_discount)->toBe('412.8440')
        ->and($lines[1]->base_unit_cost)->toBe('1362.3853');

    $this->post("/pembelian/faktur/{$id}/post")->assertSessionHasNoErrors();
    expect(DB::table('purchase_invoices')->where('id', $id)->value('status'))->toBe('POSTED');

    // What is left: 2 of line 1. A second invoice takes it.
    $left = openLines($refs['supplier']);
    expect($left)->toHaveCount(1)->and($left[0]['remaining_qty'])->toBe('2.0000');
    $second = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($left[0], '2')]]);
    $this->post("/pembelian/faktur/{$second}/post")->assertSessionHasNoErrors();
    expect(openLines($refs['supplier']))->toBe([]);

    // Hutang: one payment over both invoices (the first in part).
    $method = (string) DB::table('payment_methods')->where('code', 'CASH')->value('id') ?: cashMethod();
    $this->post("/pembelian/hutang/{$refs['supplier']}/bayar", ['paid_date' => '2026-12-10', 'payment_method_id' => $method,
        'reference' => 'TRF-1', 'allocations' => [$id => '5000', $second => '3000']])->assertSessionHasNoErrors();
    $open = collect(app(Payables::class)->invoices($refs['supplier'], true))->keyBy('id');
    expect($open[$id]['outstanding'])->toBe('5989.0000')
        ->and($open->has($second))->toBeFalse();                       // 3000 paid in full
    $this->get("/pembelian/hutang/{$refs['supplier']}")->assertInertia(fn (Assert $p) => $p->component('purchasing/payable')
        ->has('invoices', 1)->has('history', 1)->where('history.0.amount', '8000.0000')->has('history.0.allocations', 2));
});

it('refuses more than is uninvoiced, lines of another supplier, and lines a draft already holds', function () {
    $user = purchaser();
    $this->actingAs(User::findOrFail($user->id));
    $refs = receivedPo($user);
    [$first] = openLines($refs['supplier']);

    $this->post('/pembelian/faktur', ['supplier_id' => $refs['supplier'], 'invoice_date' => '2026-12-03', 'discount_amount' => '0',
        'deduction_amount' => '0', 'tax_pct' => '0', 'lines' => [invoiceLine($first, '7')]])
        ->assertSessionHasErrors(['lines.0.qty' => 'Qty melebihi yang belum difakturkan (6.0000 '.$first['unit_code'].').']);
    $this->post('/pembelian/faktur', ['supplier_id' => poSupplier(), 'invoice_date' => '2026-12-03', 'discount_amount' => '0',
        'deduction_amount' => '0', 'tax_pct' => '0', 'lines' => [invoiceLine($first, '1')]])
        ->assertSessionHasErrors(['lines.0.qty']);

    $draft = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($first, '6')]]);
    expect(collect(openLines($refs['supplier']))->pluck('goods_receipt_line_id'))->not->toContain($first['goods_receipt_line_id']);

    // Cancelling the draft frees the line again.
    $this->post("/pembelian/faktur/{$draft}/cancel")->assertSessionHasNoErrors();
    expect(collect(openLines($refs['supplier']))->pluck('goods_receipt_line_id'))->toContain($first['goods_receipt_line_id']);
});

it('locks a posted invoice, reverses it only while unpaid, and the reversal frees the receipt lines', function () {
    $user = purchaser();
    $this->actingAs(User::findOrFail($user->id));
    $refs = receivedPo($user);
    [$first, $second] = openLines($refs['supplier']);
    $id = draftInvoice(['supplier_id' => $refs['supplier'], 'supplier_invoice_no' => 'X-'.uid(), 'tax_pct' => '11',
        'lines' => [invoiceLine($first, '6'), invoiceLine($second, '3')]]);
    $this->post("/pembelian/faktur/{$id}/post");

    $this->put("/pembelian/faktur/{$id}", ['supplier_id' => $refs['supplier'], 'invoice_date' => '2026-12-03', 'discount_amount' => '0',
        'deduction_amount' => '0', 'tax_pct' => '0', 'lines' => [invoiceLine($first, '1')]])
        ->assertSessionHasErrors(['status' => 'Faktur yang sudah diposting tidak bisa diubah.']);
    $this->post("/pembelian/faktur/{$id}/cancel")->assertSessionHasErrors('status');

    $this->post("/pembelian/faktur/{$id}/reverse", ['reason' => 'Salah harga'])->assertSessionHasNoErrors();
    $reversal = DB::table('purchase_invoices')->where('reverses_id', $id)->first();
    $original = DB::table('purchase_invoices')->where('id', $id)->first();
    expect($reversal->status)->toBe('POSTED')
        ->and($reversal->total)->toBe('-'.$original->total)
        ->and(DB::table('purchase_invoice_lines')->where('purchase_invoice_id', $reversal->id)->sum('base_qty'))->toEqual(-9)
        ->and(openLines($refs['supplier']))->toHaveCount(2)                    // invoice them again
        ->and(app(Payables::class)->invoices($refs['supplier'], true))->toBe([]);
    $this->post("/pembelian/faktur/{$id}/reverse", ['reason' => 'lagi'])->assertSessionHasErrors('status');

    // A paid invoice cannot be reversed.
    [$a] = openLines($refs['supplier']);
    $paid = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($a, '1')]]);
    $this->post("/pembelian/faktur/{$paid}/post");
    $this->post("/pembelian/hutang/{$refs['supplier']}/bayar", ['paid_date' => '2026-12-10', 'payment_method_id' => cashMethod(),
        'allocations' => [$paid => '100']])->assertSessionHasNoErrors();
    $this->post("/pembelian/faktur/{$paid}/reverse", ['reason' => 'Salah'])
        ->assertSessionHasErrors(['status' => 'Faktur ini sudah ada pembayarannya; faktur balik belum bisa dibuat.']);
});

it('refuses a duplicate supplier invoice number and overpaying', function () {
    $user = purchaser();
    $this->actingAs(User::findOrFail($user->id));
    $refs = receivedPo($user);
    [$first, $second] = openLines($refs['supplier']);
    $no = 'INV-'.uid();
    $id = draftInvoice(['supplier_id' => $refs['supplier'], 'supplier_invoice_no' => $no, 'lines' => [invoiceLine($first, '1')]]);
    $this->post('/pembelian/faktur', ['supplier_id' => $refs['supplier'], 'supplier_invoice_no' => $no, 'invoice_date' => '2026-12-03',
        'discount_amount' => '0', 'deduction_amount' => '0', 'tax_pct' => '0', 'lines' => [invoiceLine($second, '1')]])
        ->assertSessionHasErrors(['supplier_invoice_no' => 'No faktur supplier ini sudah dipakai faktur lain.']);

    $this->post("/pembelian/faktur/{$id}/post");
    $this->post("/pembelian/hutang/{$refs['supplier']}/bayar", ['paid_date' => '2026-12-10', 'payment_method_id' => cashMethod(),
        'allocations' => [$id => '1500.01']])->assertSessionHasErrors("allocations.{$id}");
    expect(DB::table('payable_payments')->where('supplier_id', $refs['supplier'])->count())->toBe(0);
});

it('shows payables per supplier with due states and the dashboard counts', function () {
    $user = purchaser();
    $this->actingAs(User::findOrFail($user->id));
    $refs = receivedPo($user);
    [$first, $second] = openLines($refs['supplier']);
    $today = CarbonImmutable::now((string) config('pos.display_timezone'));
    $overdue = draftInvoice(['supplier_id' => $refs['supplier'], 'invoice_date' => $today->subDays(40)->format('Y-m-d'),
        'due_date' => $today->subDays(10)->format('Y-m-d'), 'lines' => [invoiceLine($first, '2')]]);
    $soon = draftInvoice(['supplier_id' => $refs['supplier'], 'invoice_date' => $today->format('Y-m-d'),
        'due_date' => $today->addDays(3)->format('Y-m-d'), 'lines' => [invoiceLine($second, '1')]]);
    $this->post("/pembelian/faktur/{$overdue}/post");
    $this->post("/pembelian/faktur/{$soon}/post");
    $before = app(Payables::class)->dueSoon();

    $states = collect(app(Payables::class)->invoices($refs['supplier'], true))->pluck('due_state', 'id');
    expect($states[$overdue])->toBe('OVERDUE')->and($states[$soon])->toBe('DUE_SOON');
    $row = collect(app(Payables::class)->summary())->firstWhere('supplier_id', $refs['supplier']);
    expect($row['outstanding'])->toBe('4500.0000')
        ->and($row['overdue'])->toBe('3000.0000')
        ->and($row['due_state'])->toBe('OVERDUE');
    expect($before['overdue_count'])->toBeGreaterThanOrEqual(1)->and($before['soon_count'])->toBeGreaterThanOrEqual(1);

    $this->get('/dashboard')->assertInertia(fn (Assert $p) => $p->where('payables.overdue_count', $before['overdue_count']));
    $this->get('/pembelian/hutang')->assertInertia(fn (Assert $p) => $p->component('purchasing/payables')
        ->where('suppliers', fn ($rows) => collect($rows)->contains(fn ($r) => $r['supplier_id'] === $refs['supplier'])));

    $plain = User::findOrFail(makeUser(['hq.access'])->id);
    $this->actingAs($plain)->get('/dashboard')->assertInertia(fn (Assert $p) => $p->where('payables', null));
});

it('lists products whose cost changed with margin, and makes new selling prices only for the chosen ones', function () {
    $user = purchaser(['master.edit']);
    $this->actingAs(User::findOrFail($user->id));
    $refs = receivedPo($user);
    ProductCatalog::addPrice(app(MasterDataWriter::class), $refs['product_unit'], '2000', '1', ProductCatalog::today(), null);
    [$first, $second] = openLines($refs['supplier']);

    $one = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($first, '6', '1500')]]);
    $this->post("/pembelian/faktur/{$one}/post")->assertRedirect("/pembelian/faktur/{$one}/harga");   // first purchase: "baru"
    $two = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($second, '3', '1800')]]);
    $this->post("/pembelian/faktur/{$two}/post")->assertRedirect("/pembelian/faktur/{$two}/harga");

    $this->get("/pembelian/faktur/{$two}/harga")->assertInertia(fn (Assert $p) => $p->component('purchasing/invoice-prices')
        ->has('items', 1)->where('items.0.old_cost', '1500.0000')->where('items.0.new_cost', '1800.0000')
        ->where('items.0.change_pct', '20.00')->where('items.0.price', '2000.0000')->where('items.0.margin_pct', '10.00')
        ->where('items.0.old_margin_pct', '25.00')->where('items.0.suggested_price', '2400.0000')->where('canSetPrices', true));
    $pricesBefore = DB::table('prices')->where('product_unit_id', $refs['product_unit'])->count();

    $this->post("/pembelian/faktur/{$two}/harga", ['effective_from' => ProductCatalog::today(),
        'items' => [['product_unit_id' => $refs['product_unit'], 'price' => '2400']]])->assertSessionHasNoErrors();
    expect(DB::table('prices')->where('product_unit_id', $refs['product_unit'])->count())->toBe($pricesBefore + 1)
        ->and(DB::table('prices')->where('product_unit_id', $refs['product_unit'])->orderByDesc('effective_from')->value('price'))->toBe('2400.0000');

    $noEdit = User::findOrFail(purchaser()->id);
    $this->actingAs($noEdit)->post("/pembelian/faktur/{$two}/harga", ['effective_from' => ProductCatalog::today(),
        'items' => [['product_unit_id' => $refs['product_unit'], 'price' => '9']]])->assertForbidden();
    $this->actingAs($noEdit)->get("/pembelian/faktur/{$two}/harga")->assertInertia(fn (Assert $p) => $p->where('canSetPrices', false));
});

it('needs purchase.invoice to write invoices and payable.manage to pay', function () {
    $viewer = User::findOrFail(makeUser(['hq.access', 'purchase.view'])->id);
    $this->actingAs($viewer)->get('/pembelian/faktur')->assertOk();
    $this->actingAs($viewer)->get('/pembelian/hutang')->assertOk();
    $this->actingAs($viewer)->get('/pembelian/faktur/baru')->assertForbidden();
    $this->actingAs($viewer)->post('/pembelian/hutang/'.poSupplier().'/bayar', [])->assertForbidden();
});
