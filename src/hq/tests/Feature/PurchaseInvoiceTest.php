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
| Tugas 15c (+ corrections): purchase invoices from received goods (good quantities by default, damaged only on purpose
| with a note; partial; price adjusted; discounts; PPN in the cost unless PKP), posting and reversing, the price check
| after posting, payables with one payment over several invoices and its void, and the whole chain end to end:
| PO at HQ -> pulled by the node -> received (node's real payload) -> invoiced -> paid.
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

function invoiceLine(array $open, string $qty, ?string $price = null, string $discount = '0', ?string $notes = null): array
{
    return ['goods_receipt_line_id' => $open['goods_receipt_line_id'], 'kind' => $open['kind'], 'qty' => $qty,
        'unit_price' => $price ?? $open['unit_price'], 'discount_amount' => $discount, 'notes' => $notes];
}

function openLines(string $supplier): array
{
    return app(PurchaseInvoices::class)->uninvoiced($supplier);
}

/** [good line 1, good line 2, damaged line 2] of the fixture receipt. */
function fixtureOpen(string $supplier): array
{
    $open = collect(openLines($supplier));

    return [...$open->where('kind', 'GOOD')->values()->all(), $open->firstWhere('kind', 'DAMAGED')];
}

it('runs the chain: PO at HQ, pulled by the node, received in part with damage, invoiced in two parts, paid', function () {
    setGlobalSetting('tax.pkp', false);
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

    // Faktur: good quantities ready to invoice, the damaged one offered separately; priced from the PO.
    $this->get('/pembelian/faktur/baru?supplier_id='.$refs['supplier'])
        ->assertInertia(fn (Assert $p) => $p->component('purchasing/invoice-form')->has('open', 3)->where('pkp', false)
            ->where('open.0.kind', 'GOOD')->where('open.0.unit_price', '1500.0000')->where('open.0.remaining_qty', '6.0000')
            ->where('open.1.kind', 'GOOD')->where('open.1.remaining_qty', '2.0000')
            ->where('open.2.kind', 'DAMAGED')->where('open.2.remaining_qty', '1.0000'));
    [$first, $second] = fixtureOpen($refs['supplier']);

    // Partial invoice: 4 of the 6 at an adjusted price, the 2 good of line 2, discount 1000, PPN 11% (not PKP: in the cost).
    $id = draftInvoice(['supplier_id' => $refs['supplier'], 'supplier_invoice_no' => 'INV-'.uid(), 'discount_amount' => '1000', 'tax_pct' => '11',
        'lines' => [invoiceLine($first, '4', '1600'), invoiceLine($second, '2')]]);
    $invoice = DB::table('purchase_invoices')->where('id', $id)->first();
    // 6400 + 3000 = 9400; - 1000 = 8400; PPN 924; total 9324
    expect($invoice->status)->toBe('DRAFT')
        ->and($invoice->number)->toMatch('/^HQ-FB-\d{6}-\d{6}$/')
        ->and($invoice->subtotal)->toBe('9400.0000')
        ->and($invoice->tax_amount)->toBe('924.0000')
        ->and($invoice->total)->toBe('9324.0000')
        ->and((int) $invoice->tax_in_cost)->toBe(1)
        ->and($invoice->purchase_order_id)->toBe($refs['purchase_order'])
        ->and($invoice->due_date)->toBe('2027-01-02');                  // 30 days (supplier term)
    $lines = DB::table('purchase_invoice_lines')->where('purchase_invoice_id', $id)->orderBy('line_no')->get();
    // line 1: (6400 - 680.8511 + 629.1064) / 4; line 2: (3000 - 319.1489 + 294.8936) / 2
    expect($lines[0]->allocated_discount)->toBe('680.8511')
        ->and($lines[0]->tax_amount)->toBe('629.1064')
        ->and($lines[0]->base_unit_cost)->toBe('1587.0638')
        ->and($lines[1]->base_unit_cost)->toBe('1487.8724')
        ->and($lines->pluck('qty_kind')->unique()->all())->toBe(['GOOD']);

    $this->post("/pembelian/faktur/{$id}/post")->assertSessionHasNoErrors();
    expect(DB::table('purchase_invoices')->where('id', $id)->value('status'))->toBe('POSTED');

    // What is left: 2 good of line 1 (invoiced now) and the damaged one (not invoiced: nobody ticked it).
    $left = collect(openLines($refs['supplier']));
    expect($left->pluck('kind')->all())->toBe(['GOOD', 'DAMAGED'])->and($left[0]['remaining_qty'])->toBe('2.0000');
    $second = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($left[0], '2')]]);
    $this->post("/pembelian/faktur/{$second}/post")->assertSessionHasNoErrors();
    expect(collect(openLines($refs['supplier']))->pluck('kind')->all())->toBe(['DAMAGED']);

    // Hutang: one payment over both invoices (the first in part).
    $this->post("/pembelian/hutang/{$refs['supplier']}/bayar", ['paid_date' => '2026-12-10', 'payment_method_id' => cashMethod(),
        'reference' => 'TRF-1', 'allocations' => [$id => '5000', $second => '3000']])->assertSessionHasNoErrors();
    $open = collect(app(Payables::class)->invoices($refs['supplier'], true))->keyBy('id');
    expect($open[$id]['outstanding'])->toBe('4324.0000')
        ->and($open->has($second))->toBeFalse();                       // 3000 paid in full
    $this->get("/pembelian/hutang/{$refs['supplier']}")->assertInertia(fn (Assert $p) => $p->component('purchasing/payable')
        ->has('invoices', 1)->has('history', 1)->where('history.0.amount', '8000.0000')->has('history.0.allocations', 2));
});

it('keeps PPN out of base_unit_cost for a PKP business and puts it in otherwise', function () {
    $user = purchaser();
    $this->actingAs(User::findOrFail($user->id));
    $refs = receivedPo($user);
    [$first, $second] = fixtureOpen($refs['supplier']);

    setGlobalSetting('tax.pkp', true);
    $pkp = draftInvoice(['supplier_id' => $refs['supplier'], 'tax_pct' => '10', 'lines' => [invoiceLine($first, '6', '1000')]]);
    setGlobalSetting('tax.pkp', false);
    $notPkp = draftInvoice(['supplier_id' => $refs['supplier'], 'tax_pct' => '10', 'lines' => [invoiceLine($second, '2', '1000')]]);

    expect(DB::table('purchase_invoice_lines')->where('purchase_invoice_id', $pkp)->value('base_unit_cost'))->toBe('1000.0000')
        ->and((int) DB::table('purchase_invoices')->where('id', $pkp)->value('tax_in_cost'))->toBe(0)
        ->and(DB::table('purchase_invoice_lines')->where('purchase_invoice_id', $notPkp)->value('base_unit_cost'))->toBe('1100.0000')
        ->and((int) DB::table('purchase_invoices')->where('id', $notPkp)->value('tax_in_cost'))->toBe(1)
        ->and(DB::table('purchase_invoices')->where('id', $pkp)->value('total'))->toBe('6600.0000');   // the invoice is the same either way
});

it('invoices damaged goods only when ticked on purpose, with a note', function () {
    $user = purchaser();
    $this->actingAs(User::findOrFail($user->id));
    $refs = receivedPo($user);
    [, , $damaged] = fixtureOpen($refs['supplier']);

    $this->post('/pembelian/faktur', ['supplier_id' => $refs['supplier'], 'invoice_date' => '2026-12-03', 'discount_amount' => '0',
        'deduction_amount' => '0', 'tax_pct' => '0', 'lines' => [invoiceLine($damaged, '1')]])
        ->assertSessionHasErrors(['lines.0.notes' => 'Barang rusak ikut difakturkan: keterangan wajib diisi.']);
    $this->post('/pembelian/faktur', ['supplier_id' => $refs['supplier'], 'invoice_date' => '2026-12-03', 'discount_amount' => '0',
        'deduction_amount' => '0', 'tax_pct' => '0', 'lines' => [invoiceLine($damaged, '2', notes: 'Supplier tetap menagih')]])
        ->assertSessionHasErrors(['lines.0.qty']);                       // only 1 damaged

    $id = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($damaged, '1', notes: 'Supplier tetap menagih, klaim terpisah')]]);
    $line = DB::table('purchase_invoice_lines')->where('purchase_invoice_id', $id)->first();
    expect($line->qty_kind)->toBe('DAMAGED')->and($line->notes)->toBe('Supplier tetap menagih, klaim terpisah')
        ->and(collect(openLines($refs['supplier']))->pluck('kind')->all())->toBe(['GOOD', 'GOOD']);
    $this->get("/pembelian/faktur/{$id}")->assertInertia(fn (Assert $p) => $p->where('lines.0.qty_kind', 'DAMAGED'));
});

it('refuses more than is uninvoiced, lines of another supplier, and lines a draft already holds', function () {
    $user = purchaser();
    $this->actingAs(User::findOrFail($user->id));
    $refs = receivedPo($user);
    [$first] = fixtureOpen($refs['supplier']);

    $this->post('/pembelian/faktur', ['supplier_id' => $refs['supplier'], 'invoice_date' => '2026-12-03', 'discount_amount' => '0',
        'deduction_amount' => '0', 'tax_pct' => '0', 'lines' => [invoiceLine($first, '7')]])
        ->assertSessionHasErrors(['lines.0.qty' => 'Qty melebihi yang belum difakturkan (6.0000 '.$first['unit_code'].').']);
    $this->post('/pembelian/faktur', ['supplier_id' => poSupplier(), 'invoice_date' => '2026-12-03', 'discount_amount' => '0',
        'deduction_amount' => '0', 'tax_pct' => '0', 'lines' => [invoiceLine($first, '1')]])
        ->assertSessionHasErrors(['lines.0.qty']);

    $draft = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($first, '6')]]);
    expect(collect(openLines($refs['supplier']))->pluck('key'))->not->toContain($first['key']);

    // Cancelling the draft frees the line again.
    $this->post("/pembelian/faktur/{$draft}/cancel")->assertSessionHasNoErrors();
    expect(collect(openLines($refs['supplier']))->pluck('key'))->toContain($first['key']);
});

it('locks a posted invoice, reverses it only while unpaid, and the reversal frees the receipt lines', function () {
    $user = purchaser();
    $this->actingAs(User::findOrFail($user->id));
    $refs = receivedPo($user);
    [$first, $second] = fixtureOpen($refs['supplier']);
    $id = draftInvoice(['supplier_id' => $refs['supplier'], 'supplier_invoice_no' => 'X-'.uid(), 'tax_pct' => '11',
        'lines' => [invoiceLine($first, '6'), invoiceLine($second, '2')]]);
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
        ->and(DB::table('purchase_invoice_lines')->where('purchase_invoice_id', $reversal->id)->sum('base_qty'))->toEqual(-8)
        ->and(openLines($refs['supplier']))->toHaveCount(3)                    // invoice them again
        ->and(app(Payables::class)->invoices($refs['supplier'], true))->toBe([]);
    $this->post("/pembelian/faktur/{$id}/reverse", ['reason' => 'lagi'])->assertSessionHasErrors('status');

    // A paid invoice cannot be reversed.
    [$a] = fixtureOpen($refs['supplier']);
    $paid = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($a, '1')]]);
    $this->post("/pembelian/faktur/{$paid}/post");
    $this->post("/pembelian/hutang/{$refs['supplier']}/bayar", ['paid_date' => '2026-12-10', 'payment_method_id' => cashMethod(),
        'allocations' => [$paid => '100']])->assertSessionHasNoErrors();
    $this->post("/pembelian/faktur/{$paid}/reverse", ['reason' => 'Salah'])
        ->assertSessionHasErrors(['status' => 'Faktur ini sudah ada pembayarannya; faktur balik belum bisa dibuat.']);
});

it('voids a payment with a reversing document and a reason, after which the invoice can be reversed', function () {
    $user = purchaser(['payable.void']);
    $this->actingAs(User::findOrFail($user->id));
    $refs = receivedPo($user);
    [$first, $second] = fixtureOpen($refs['supplier']);
    $a = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($first, '6')]]);
    $b = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($second, '2')]]);
    $this->post("/pembelian/faktur/{$a}/post");
    $this->post("/pembelian/faktur/{$b}/post");
    $this->post("/pembelian/hutang/{$refs['supplier']}/bayar", ['paid_date' => '2026-12-10', 'payment_method_id' => cashMethod(),
        'allocations' => [$a => '9000', $b => '1000']])->assertSessionHasNoErrors();
    $payment = (int) DB::table('payable_payments')->where('supplier_id', $refs['supplier'])->value('id');

    $this->post("/pembelian/hutang/{$refs['supplier']}/bayar/{$payment}/void", ['reason' => ''])
        ->assertSessionHasErrors(['reason' => 'Alasan wajib diisi.']);
    $this->post("/pembelian/hutang/{$refs['supplier']}/bayar/{$payment}/void", ['reason' => 'Transfer ditolak bank'])->assertSessionHasNoErrors();

    $void = DB::table('payable_payments')->where('reverses_id', $payment)->first();
    expect($void->amount)->toBe('-10000.0000')
        ->and($void->number)->toMatch('/^HQ-BH-\d{6}-\d{6}$/')
        ->and($void->notes)->toContain('Transfer ditolak bank')
        ->and(DB::table('payable_payments')->where('id', $payment)->exists())->toBeTrue()          // nothing deleted
        ->and(lastAudit('payable_payments', (string) $payment)->action)->toBe('VOID')
        ->and(app(PurchaseInvoices::class)->paid($a))->toBe('0.0000');
    $history = app(Payables::class)->history($refs['supplier']);
    expect(collect($history)->firstWhere('id', $payment)['voided_by_number'])->toBe($void->number);

    $this->post("/pembelian/hutang/{$refs['supplier']}/bayar/{$payment}/void", ['reason' => 'lagi'])
        ->assertSessionHasErrors(['void' => 'Pembayaran ini sudah dibatalkan.']);
    $this->post("/pembelian/hutang/{$refs['supplier']}/bayar/{$void->id}/void", ['reason' => 'balik balik'])->assertSessionHasErrors('void');

    // Unpaid again: the invoice can be reversed.
    $this->post("/pembelian/faktur/{$a}/reverse", ['reason' => 'Salah supplier'])->assertSessionHasNoErrors();

    // Without payable.void: refused.
    $this->actingAs(User::findOrFail(purchaser()->id))
        ->post("/pembelian/hutang/{$refs['supplier']}/bayar/{$payment}/void", ['reason' => 'tanpa izin'])->assertForbidden();
});

it('takes the default PO price from the last posted invoice of the supplier, else from its last PO', function () {
    $user = purchaser();
    $this->actingAs(User::findOrFail($user->id));
    $refs = receivedPo($user);                                            // its PO price is 1500
    expect(poService()->lastPrice($refs['supplier'], $refs['product_unit']))->toBe('1500.0000');

    [$first] = fixtureOpen($refs['supplier']);
    $draft = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($first, '6', '1625')]]);
    expect(poService()->lastPrice($refs['supplier'], $refs['product_unit']))->toBe('1500.0000');   // a draft does not count
    $this->post("/pembelian/faktur/{$draft}/post");
    expect(poService()->lastPrice($refs['supplier'], $refs['product_unit']))->toBe('1625.0000');

    $sku = (string) DB::table('products')->where('id', $refs['product'])->value('sku');
    $this->getJson('/pembelian/po/products?q='.$sku.'&supplier_id='.$refs['supplier'])->assertJsonPath('0.units.0.last_price', '1625.0000');
});

it('refuses a duplicate supplier invoice number and overpaying', function () {
    $user = purchaser();
    $this->actingAs(User::findOrFail($user->id));
    $refs = receivedPo($user);
    [$first, $second] = fixtureOpen($refs['supplier']);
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
    [$first, $second] = fixtureOpen($refs['supplier']);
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
    [$first, $second] = fixtureOpen($refs['supplier']);

    $one = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($first, '6', '1500')]]);
    $this->post("/pembelian/faktur/{$one}/post")->assertRedirect("/pembelian/faktur/{$one}/harga");   // first purchase: "baru"
    $two = draftInvoice(['supplier_id' => $refs['supplier'], 'lines' => [invoiceLine($second, '2', '1800')]]);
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
