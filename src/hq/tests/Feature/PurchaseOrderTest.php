<?php

use App\Models\User;
use App\Support\MasterData\MasterDataWriter;
use App\Support\MasterData\WriteContext;
use App\Support\Purchasing\PurchaseOrderPdf;
use Illuminate\Support\Facades\DB;
use Inertia\Testing\AssertableInertia as Assert;

/*
| Tugas 15a: purchase orders at HQ — draft, send (pulled by the target node only, without purchase prices), received
| quantities derived from the node's goods receipts, close with a reason, cancel, last supplier price, PDF.
*/

function buyer(): object
{
    return makeUser(['hq.access', 'purchase.view', 'purchase.order']);
}

/** A goods receipt as the node stores it (what a push brings), straight into HQ's tables: [line id => [good, damaged]] base qty. */
function storedReceipt(object $node, string $po, array $lines, string $user): string
{
    $id = id7();
    DB::table('goods_receipts')->insert(['id' => $id, 'node_id' => $node->id, 'number' => 'TB-'.substr($id, -10), 'source' => 'SUPPLIER',
        'purchase_order_id' => $po, 'supplier_id' => DB::table('purchase_orders')->where('id', $po)->value('supplier_id'),
        'received_at' => '2026-12-02 03:00:00.000', 'created_by' => $user]);
    foreach ($lines as $lineId => [$good, $damaged]) {
        $pol = DB::table('purchase_order_lines')->where('id', $lineId)->first();
        DB::table('goods_receipt_lines')->insert(['id' => id7(), 'goods_receipt_id' => $id, 'purchase_order_line_id' => $lineId,
            'product_id' => $pol->product_id, 'product_unit_id' => $pol->product_unit_id, 'location_id' => $node->location,
            'qty' => $good, 'conversion' => '1', 'base_qty' => $good, 'damaged_base_qty' => $damaged]);
    }

    return $id;
}

it('saves a draft with a numbered PO, replaces its lines while draft, and never sends a draft to a node', function () {
    $user = buyer();
    $node = syncNode();
    $supplier = poSupplier();
    $a = syncProduct();
    $b = syncProduct();

    $po = draftPo($user, $supplier, $node->id, [[$a[1], '10', '1500'], [$b[1], '5', '2000.5']]);
    $row = DB::table('purchase_orders')->where('id', $po)->first();
    expect($row->status)->toBe('DRAFT')
        ->and($row->number)->toMatch('/^HQ-PO-\d{6}-\d{6}$/')
        ->and((int) $row->version)->toBe(0)
        ->and(DB::table('purchase_order_lines')->where('purchase_order_id', $po)->count())->toBe(2)
        ->and(lastAudit('purchase_orders', $po)->action)->toBe('CREATE');

    $this->put("/pembelian/po/{$po}", [
        'supplier_id' => $supplier, 'target_node_id' => $node->id, 'order_date' => '2026-12-01',
        'lines' => [['product_unit_id' => $b[1], 'qty' => '7', 'unit_price' => '2100']],
    ])->assertSessionHasNoErrors();
    $lines = DB::table('purchase_order_lines')->where('purchase_order_id', $po)->get();
    expect($lines)->toHaveCount(1)
        ->and($lines[0]->qty)->toBe('7.0000')
        ->and($lines[0]->product_id)->toBe($b[0])
        ->and(lastAudit('purchase_orders', $po)->action)->toBe('UPDATE');

    expect(pulledRows(pullAll($node), 'purchase_orders'))->toBe([]);
});

it('refuses an empty PO, zero quantities, a non-supplier and an HQ target', function () {
    $user = buyer();
    $node = syncNode();
    $supplier = poSupplier();
    $a = syncProduct();
    $customer = app(MasterDataWriter::class)->create('contacts', ['code' => uid('C'), 'name' => 'Pelanggan', 'is_customer' => true],
        WriteContext::system());

    $this->actingAs(User::findOrFail($user->id));
    $this->post('/pembelian/po', ['supplier_id' => $supplier, 'target_node_id' => $node->id, 'order_date' => '2026-12-01', 'lines' => []])
        ->assertSessionHasErrors(['lines' => 'PO harus berisi minimal satu barang.']);
    $this->post('/pembelian/po', ['supplier_id' => $supplier, 'target_node_id' => $node->id, 'order_date' => '2026-12-01',
        'lines' => [['product_unit_id' => $a[1], 'qty' => '0', 'unit_price' => '100']]])
        ->assertSessionHasErrors(['lines.0.qty' => 'Qty harus lebih dari 0.']);
    $this->post('/pembelian/po', ['supplier_id' => $customer, 'target_node_id' => hqNodeId(), 'order_date' => '2026-12-01',
        'lines' => [['product_unit_id' => $a[1], 'qty' => '1', 'unit_price' => '100']]])
        ->assertSessionHasErrors(['supplier_id', 'target_node_id']);
});

it('sends a PO to its target node only: header and lines with their own versions, without the purchase price', function () {
    $user = buyer();
    $node = syncNode();
    $other = syncNode();
    $a = syncProduct();
    $b = syncProduct();
    $po = draftPo($user, poSupplier(), $node->id, [[$a[1], '10', '1500'], [$b[1], '5', '2000']]);
    $before = pullAll($node);
    $since = (int) DB::table('master_version')->value('last_version');

    $this->post("/pembelian/po/{$po}/send")->assertSessionHasNoErrors();

    $changes = pullAll($node, $since);
    $headers = pulledRows($changes, 'purchase_orders');
    $lines = pulledRows($changes, 'purchase_order_lines');
    expect($headers)->toHaveCount(1)
        ->and($headers[0]['id'])->toBe($po)
        ->and($headers[0]['status'])->toBe('SENT')
        ->and($lines)->toHaveCount(2)
        ->and(array_key_exists('unit_price', $lines[0]))->toBeFalse()
        ->and($lines[0]['qty'])->toBe('10.0000');
    $versions = array_map(fn ($c) => $c['version'], array_filter($changes, fn ($c) => str_starts_with($c['table'], 'purchase_order')));
    expect(count(array_unique($versions)))->toBe(3);
    expect(pulledRows(pullAll($other), 'purchase_orders'))->toBe([])
        ->and(pulledRows(pullAll($other), 'purchase_order_lines'))->toBe([]);
    expect(count($before))->toBeGreaterThan(0);

    // Locked once sent.
    $this->put("/pembelian/po/{$po}", ['supplier_id' => DB::table('purchase_orders')->where('id', $po)->value('supplier_id'),
        'target_node_id' => $node->id, 'order_date' => '2026-12-01', 'lines' => [['product_unit_id' => $a[1], 'qty' => '1', 'unit_price' => '1']]])
        ->assertSessionHasErrors(['status' => 'PO yang sudah dikirim tidak bisa diubah.']);
    $this->post("/pembelian/po/{$po}/send")->assertSessionHasErrors('status');
    $this->get("/pembelian/po/{$po}/edit")->assertStatus(409);
});

it('derives received, damaged, remaining and excess per line from the node receipts (partial, then complete)', function () {
    $user = buyer();
    $node = syncNode();
    $a = syncProduct();
    $b = syncProduct();
    $box = extraUnit($b, '12');
    $po = draftPo($user, poSupplier(), $node->id, [[$a[1], '10', '1500'], [$box, '2', '24000']]);
    $this->post("/pembelian/po/{$po}/send");
    [$la, $lb] = poLines($po);
    expect(poService()->receiveState($po))->toBe('NONE');

    storedReceipt($node, $po, [$la => ['4.0000', '1.0000'], $lb => ['12.0000', '0']], $user->id);
    $lines = poService()->lines($po);
    expect($lines[0]['received_qty'])->toBe('5.0000')
        ->and($lines[0]['damaged_qty'])->toBe('1.0000')
        ->and($lines[0]['remaining_qty'])->toBe('5.0000')
        ->and($lines[1]['received_qty'])->toBe('1.0000')      // 12 PCS = 1 BOX of 12
        ->and($lines[1]['remaining_qty'])->toBe('1.0000')
        ->and(poService()->receiveState($po))->toBe('PARTIAL');

    $this->get('/pembelian/po?status=SENT')->assertInertia(fn (Assert $p) => $p->component('purchasing/orders')
        ->where('orders.data', fn ($rows) => collect($rows)->firstWhere('id', $po)['receive_state'] === 'PARTIAL'));

    storedReceipt($node, $po, [$la => ['7.0000', '0'], $lb => ['12.0000', '0']], $user->id);
    $lines = poService()->lines($po);
    expect($lines[0]['remaining_qty'])->toBe('0.0000')
        ->and($lines[0]['excess_qty'])->toBe('2.0000')
        ->and($lines[1]['remaining_qty'])->toBe('0.0000')
        ->and(poService()->receiveState($po))->toBe('COMPLETE');
    $this->get("/pembelian/po/{$po}")->assertInertia(fn (Assert $p) => $p->component('purchasing/order')
        ->where('order.receive_state', 'COMPLETE')->has('receipts', 2)->where('lines.0.excess_qty', '2.0000'));

    // Complete: closed without a reason; the node pulls the new status.
    $since = (int) DB::table('master_version')->value('last_version');
    $this->post("/pembelian/po/{$po}/close")->assertSessionHasNoErrors();
    expect(pulledRows(pullAll($node, $since), 'purchase_orders')[0]['status'])->toBe('CLOSED');
});

it('closes an incomplete PO only with a reason, and cancels only what nothing was received against', function () {
    $user = buyer();
    $node = syncNode();
    $a = syncProduct();
    $partial = draftPo($user, poSupplier(), $node->id, [[$a[1], '10', '1500']]);
    $this->post("/pembelian/po/{$partial}/send");
    storedReceipt($node, $partial, [poLines($partial)[0] => ['3.0000', '0']], $user->id);

    $this->post("/pembelian/po/{$partial}/cancel", ['reason' => 'Supplier tutup'])
        ->assertSessionHasErrors(['status' => 'Sudah ada barang yang diterima: tutup PO, jangan dibatalkan.']);
    $this->post("/pembelian/po/{$partial}/close", ['reason' => ''])
        ->assertSessionHasErrors(['reason' => 'PO belum diterima lengkap: alasan wajib diisi.']);
    $this->post("/pembelian/po/{$partial}/close", ['reason' => 'Sisa tidak dikirim supplier'])->assertSessionHasNoErrors();
    $row = DB::table('purchase_orders')->where('id', $partial)->first();
    expect($row->status)->toBe('CLOSED')->and($row->close_reason)->toBe('Sisa tidak dikirim supplier')
        ->and($row->closed_by)->toBe($user->id)->and(lastAudit('purchase_orders', $partial)->action)->toBe('CLOSE');

    $draft = draftPo($user, poSupplier(), $node->id, [[$a[1], '1', '100']]);
    $this->post("/pembelian/po/{$draft}/cancel", ['reason' => ''])->assertSessionHasErrors(['reason' => 'Alasan wajib diisi.']);
    $this->post("/pembelian/po/{$draft}/cancel", ['reason' => 'Salah supplier'])->assertSessionHasNoErrors();
    expect(DB::table('purchase_orders')->where('id', $draft)->value('status'))->toBe('CANCELLED')
        ->and(versionOf('purchase_orders', $draft))->toBe(0);         // a draft never reached the node

    $sent = draftPo($user, poSupplier(), $node->id, [[$a[1], '1', '100']]);
    $this->post("/pembelian/po/{$sent}/send");
    $since = (int) DB::table('master_version')->value('last_version');
    $this->post("/pembelian/po/{$sent}/cancel", ['reason' => 'Tidak jadi'])->assertSessionHasNoErrors();
    expect(pulledRows(pullAll($node, $since), 'purchase_orders')[0]['status'])->toBe('CANCELLED');
    $this->post("/pembelian/po/{$sent}/close", ['reason' => 'x'])->assertSessionHasErrors('status');
});

it('fills the purchase price from the last PO of that supplier for that unit', function () {
    $user = buyer();
    $node = syncNode();
    $supplier = poSupplier();
    $otherSupplier = poSupplier();
    $a = syncProduct();
    $box = extraUnit($a, '6');
    draftPo($user, $supplier, $node->id, [[$a[1], '1', '1000'], [$box, '1', '5900']], '2026-11-01');
    draftPo($user, $supplier, $node->id, [[$a[1], '1', '1100']], '2026-11-15');
    draftPo($user, $otherSupplier, $node->id, [[$a[1], '1', '900']], '2026-11-20');
    $sku = (string) DB::table('products')->where('id', $a[0])->value('sku');

    $found = $this->getJson('/pembelian/po/products?q='.$sku.'&supplier_id='.$supplier)->assertOk()->json();
    $units = collect($found[0]['units'])->keyBy('id');
    expect($found)->toHaveCount(1)
        ->and($units[$a[1]]['last_price'])->toBe('1100.0000')
        ->and($units[$box]['last_price'])->toBe('5900.0000');

    $fresh = poSupplier();
    expect($this->getJson('/pembelian/po/products?q='.$sku.'&supplier_id='.$fresh)->json('0.units.0.last_price'))->toBeNull();
});

it('prints the PO as a PDF with the receipt letterhead', function () {
    $user = buyer();
    $writer = app(MasterDataWriter::class);
    $store = 'Toko Kop '.uid();
    $existing = DB::table('settings')->whereNull('branch_id')->where('setting_key', 'receipt.store_name')->value('id');
    $existing === null
        ? $writer->create('settings', ['branch_id' => null, 'setting_key' => 'receipt.store_name', 'setting_value' => json_encode($store)], WriteContext::system())
        : $writer->update('settings', (string) $existing, ['setting_value' => json_encode($store)], WriteContext::system());
    $a = syncProduct();
    $po = draftPo($user, poSupplier(), syncNode()->id, [[$a[1], '3', '1250']]);

    $response = $this->get("/pembelian/po/{$po}/pdf")->assertOk()->assertHeader('Content-Type', 'application/pdf');
    expect(substr((string) $response->getContent(), 0, 5))->toBe('%PDF-');

    $order = ['number' => 'HQ-PO-1', 'status' => 'DRAFT', 'order_date' => '2026-12-01', 'expected_date' => null, 'node_code' => 'TK01',
        'node_name' => 'Toko', 'supplier_name' => 'PT <Pemasok>', 'supplier_address' => null, 'supplier_phone' => null,
        'sales_rep_name' => null, 'notes' => null, 'created_by_name' => 'Admin'];
    $html = app(PurchaseOrderPdf::class)->html($order, poService()->lines($po));
    expect($html)->toContain($store)->toContain('PT &lt;Pemasok&gt;')->toContain('1.250')->toContain('3.750')->toContain('DRAFT');
});

it('needs purchase.view to read and purchase.order to change', function () {
    $node = syncNode();
    $a = syncProduct();
    $po = draftPo(buyer(), poSupplier(), $node->id, [[$a[1], '1', '100']]);

    $viewer = User::findOrFail(makeUser(['hq.access', 'purchase.view'])->id);
    $this->actingAs($viewer)->get('/pembelian/po')->assertOk();
    $this->actingAs($viewer)->get("/pembelian/po/{$po}")->assertInertia(fn (Assert $p) => $p->where('canEdit', false));
    $this->actingAs($viewer)->get('/pembelian/po/baru')->assertForbidden();
    $this->actingAs($viewer)->post("/pembelian/po/{$po}/send")->assertForbidden();

    $nobody = User::findOrFail(makeUser(['hq.access'])->id);
    $this->actingAs($nobody)->get('/pembelian/po')->assertForbidden();
    $this->actingAs($nobody)->get('/pembelian')->assertForbidden();
});

it('filters the PO list by status, supplier, node and date', function () {
    $user = buyer();
    $node = syncNode();
    $other = syncNode();
    $supplier = poSupplier();
    $a = syncProduct();
    $one = draftPo($user, $supplier, $node->id, [[$a[1], '1', '100']], '2026-10-05');
    $two = draftPo($user, $supplier, $other->id, [[$a[1], '2', '100']], '2026-10-20');
    $this->post("/pembelian/po/{$two}/send");

    $ids = fn (string $query) => collect($this->get('/pembelian/po?'.$query)->viewData('page')['props']['orders']['data'])->pluck('id')->all();
    expect($ids("supplier_id={$supplier}"))->toEqualCanonicalizing([$one, $two])
        ->and($ids("supplier_id={$supplier}&status=SENT"))->toBe([$two])
        ->and($ids("supplier_id={$supplier}&node_id={$node->id}"))->toBe([$one])
        ->and($ids("supplier_id={$supplier}&from=2026-10-10&to=2026-10-31"))->toBe([$two]);
    $this->get('/pembelian/po/baru')->assertInertia(fn (Assert $p) => $p->component('purchasing/order-form'));
    $this->get('/pembelian')->assertInertia(fn (Assert $p) => $p->component('purchasing/index'));
});
