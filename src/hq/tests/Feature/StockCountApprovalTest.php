<?php

use App\Models\User;
use Illuminate\Support\Facades\DB;
use Inertia\Testing\AssertableInertia as Assert;

/*
| Tugas 16b at HQ: submitted counts listed per node/status, the detail with system stock at counting time, counted,
| difference and its value at the last purchase invoice price (with total), approve/reject (note required) once,
| and the decision pulled by that node only.
*/

/** A pushed count with two lines: 8 of 10 (-2) and 5 of 5 (no difference). [count id, product with difference]. */
function pushedCount(object $node): array
{
    $user = makeUser()->id;
    $a = syncProduct();
    $b = syncProduct();
    static $outbox = 100;
    $doc = stockCountDoc($node, $user, $a, ++$outbox);
    $doc['payload']['tables'][1]['rows'][] = ['id' => id7(), 'stock_count_id' => $doc['doc_id'], 'product_id' => $b[0], 'product_unit_id' => $b[1],
        'expiry_date' => null, 'system_qty' => '5.0000', 'counted_qty' => '5.0000', 'entered_qty' => '5.0000', 'is_zeroed' => 0,
        'counted_at' => '2026-12-03 02:10:00.000', 'counted_by' => $user];
    $result = push($node, [$doc])->json('results.0');
    expect($result['status'])->toBe('accepted', (string) json_encode($result));

    return [$doc['doc_id'], $a];
}

it('shows the difference with its value at the last purchase invoice price, and filters lines with a difference', function () {
    $approver = makeUser(['hq.access', 'stock.view', 'stock.count.approve', 'purchase.view', 'purchase.order', 'purchase.invoice']);
    $this->actingAs(User::findOrFail($approver->id));
    $node = syncNode();
    [$count, $product] = pushedCount($node);

    // Without an invoice: no price.
    $this->get("/stok/opname/{$count}")->assertInertia(fn (Assert $p) => $p->component('stock/count')
        ->where('count.state', 'WAITING')->has('lines', 2)->where('unpriced', 1)->where('total_value', '0.0000'));

    // A posted invoice of 1250 per base unit for the product: -2 x 1250 = -2500.
    $supplier = poSupplier();
    DB::table('purchase_invoices')->insert(['number' => 'FB-'.uid(), 'supplier_id' => $supplier, 'invoice_date' => '2026-12-01', 'subtotal' => '1250',
        'total' => '1250', 'status' => 'POSTED', 'posted_at' => '2026-12-01 01:00:00.000', 'created_by' => $approver->id]);
    $invoice = (int) DB::table('purchase_invoices')->where('supplier_id', $supplier)->value('id');
    DB::table('purchase_invoice_lines')->insert(['purchase_invoice_id' => $invoice, 'line_no' => 1, 'product_id' => $product[0],
        'product_unit_id' => $product[1], 'qty' => '1', 'base_qty' => '1', 'unit_price' => '1250', 'line_total' => '1250', 'base_unit_cost' => '1250']);

    $this->get("/stok/opname/{$count}?selisih=1")->assertInertia(fn (Assert $p) => $p->has('lines', 1)
        ->where('lines.0.system_qty', '10.0000')->where('lines.0.counted_qty', '8.0000')->where('lines.0.diff_qty', '-2.0000')
        ->where('lines.0.unit_cost', '1250.0000')->where('lines.0.diff_value', '-2500.0000')
        ->where('total_value', '-2500.0000')->where('unpriced', 0)->where('canDecide', true));
    $this->get('/stok/opname?state=WAITING&node_id='.$node->id)->assertInertia(fn (Assert $p) => $p->component('stock/counts')
        ->has('counts.data', 1)->where('counts.data.0.diff_count', 1));
});

it('values a Stok Awal count at the opening cost from RMS 2, not at the last invoice price', function () {
    $approver = makeUser(['hq.access', 'stock.view', 'stock.count.approve']);
    $this->actingAs(User::findOrFail($approver->id));
    $node = syncNode();
    $a = syncProduct();
    $b = syncProduct();
    static $outbox = 500;
    $doc = stockCountDoc($node, $approver->id, $a, ++$outbox);
    $doc['payload']['tables'][0]['rows'][0]['kind'] = 'OPENING';
    $doc['payload']['tables'][1]['rows'][0] = array_merge($doc['payload']['tables'][1]['rows'][0], ['system_qty' => '0.0000', 'counted_qty' => '12.0000']);
    $doc['payload']['tables'][1]['rows'][] = ['id' => id7(), 'stock_count_id' => $doc['doc_id'], 'product_id' => $b[0], 'product_unit_id' => $b[1],
        'expiry_date' => null, 'system_qty' => '0.0000', 'counted_qty' => '3.0000', 'entered_qty' => '3.0000', 'is_zeroed' => 0,
        'counted_at' => '2026-12-03 02:10:00.000', 'counted_by' => $approver->id];
    expect(push($node, [$doc])->json('results.0.status'))->toBe('accepted');
    DB::table('opening_costs')->insert(['product_id' => $a[0], 'base_unit_cost' => '2900.0000', 'source' => 'RMS2', 'source_detail' => 'WEIGHTED',
        'imported_at' => '2026-12-04 00:00:00.000']);

    // 12 x 2900 = 34800; product b has no opening cost.
    $this->get("/stok/opname/{$doc['doc_id']}")->assertInertia(fn (Assert $p) => $p->component('stock/count')
        ->where('count.kind', 'OPENING')->where('cost_source', 'OPENING')->where('total_value', '34800.0000')->where('unpriced', 1)
        ->where('lines', fn ($lines) => collect($lines)->firstWhere('unit_cost', '2900.0000')['diff_value'] === '34800.0000'));
    $this->get('/stok/opname?node_id='.$node->id)->assertInertia(fn (Assert $p) => $p->where('counts.data.0.kind', 'OPENING'));
});

it('approves once, rejects only with a note, and the decision reaches that node only', function () {
    $approver = makeUser(['hq.access', 'stock.view', 'stock.count.approve']);
    $this->actingAs(User::findOrFail($approver->id));
    $node = syncNode();
    $other = syncNode();
    [$count] = pushedCount($node);
    [$second] = pushedCount($node);
    $since = (int) DB::table('master_version')->value('last_version');

    $this->post("/stok/opname/{$second}/decide", ['decision' => 'REJECTED', 'notes' => ''])
        ->assertSessionHasErrors(['notes' => 'Catatan wajib diisi untuk menolak.']);
    $this->post("/stok/opname/{$second}/decide", ['decision' => 'REJECTED', 'notes' => 'Hitung ulang rak B'])->assertSessionHasNoErrors();
    $this->post("/stok/opname/{$count}/decide", ['decision' => 'APPROVED'])->assertSessionHasNoErrors();
    $this->post("/stok/opname/{$count}/decide", ['decision' => 'REJECTED', 'notes' => 'x'])
        ->assertSessionHasErrors(['decision' => 'Stok opname ini sudah diputuskan.']);

    $pulled = collect(pulledRows(pullAll($node, $since), 'stock_count_approvals'))->keyBy('stock_count_id');
    expect($pulled[$count]['decision'])->toBe('APPROVED')
        ->and($pulled[$second]['decision'])->toBe('REJECTED')
        ->and($pulled[$second]['notes'])->toBe('Hitung ulang rak B')
        ->and(pulledRows(pullAll($other, $since), 'stock_count_approvals'))->toBe([])
        ->and(lastAudit('stock_count_approvals', (string) DB::table('stock_count_approvals')->where('stock_count_id', $count)->value('id'))->action)
        ->toBe('APPROVE');
});

it('needs stock.count.approve to decide', function () {
    $viewer = User::findOrFail(makeUser(['hq.access', 'stock.view'])->id);
    [$count] = pushedCount(syncNode());

    $this->actingAs($viewer)->get("/stok/opname/{$count}")->assertInertia(fn (Assert $p) => $p->where('canDecide', false));
    $this->actingAs($viewer)->post("/stok/opname/{$count}/decide", ['decision' => 'APPROVED'])->assertForbidden();
    $this->actingAs(User::findOrFail(makeUser(['hq.access'])->id))->get('/stok/opname')->assertForbidden();
});
