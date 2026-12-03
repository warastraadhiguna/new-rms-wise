<?php

use App\Support\MasterData\MasterDataWriter;
use App\Support\MasterData\WriteContext;
use Illuminate\Support\Facades\Artisan;
use Illuminate\Support\Facades\DB;
use Inertia\Testing\AssertableInertia as Assert;

/*
| Tugas 14: HQ stock balances from the pushed ledger copies (same transaction as the document), the Stok page (mixed
| format like the cashier), the Kartu Stok with a running balance, and the integrity check.
*/

function boxUnit(array $product, string $conversion = '24'): string
{
    $writer = app(MasterDataWriter::class);
    $box = $writer->create('units', ['code' => uid('BOX'), 'name' => 'Box'], WriteContext::system());
    $writer->create('product_units', ['product_id' => $product[0], 'unit_id' => $box, 'conversion' => $conversion, 'sort_order' => 1], WriteContext::system());

    return (string) DB::table('units')->where('id', $box)->value('code');
}

function hqBalance(object $node, string $product): string
{
    return (string) DB::table('stock_balances')->where('location_id', $node->location)->where('product_id', $product)->sum('base_qty');
}

it('keeps HQ balances equal to SUM(ledger) after many pushes from two nodes, duplicates included', function () {
    $nodes = [syncNode(), syncNode()];
    $cashier = makeUser()->id;
    $products = [syncProduct(), syncProduct(), syncProduct()];
    $outbox = [1, 1];
    $expected = [];

    foreach ($nodes as $i => $node) {
        $shift = id7();
        $docs = [shiftDoc($node, $shift, id7(), $cashier, outbox: $outbox[$i]++)];
        foreach ($products as $k => $product) {
            $docs[] = adjustmentDoc($node, $cashier, [[$product[0], '30.0000', '2027-01-31'], [$product[0], '5.5000', null]], $outbox[$i]++);
            $expected[$i][$k] = 35.5;
        }
        for ($s = 0; $s < 12; $s++) {                       // 12 sales of 2 per node, spread over the products
            $k = $s % 3;
            $docs[] = saleDoc($node, id7(), $shift, $cashier, $products[$k], $outbox[$i]++);
            $expected[$i][$k] -= 2;
        }
        $results = push($node, $docs)->assertOk()->json('results');
        expect(array_unique(array_column($results, 'status')))->toBe(['accepted']);

        // The node did not get the answer and sends the same batch again: nothing moves.
        expect(array_unique(array_column(push($node, $docs)->json('results'), 'status')))->toBe(['duplicate']);

        // The shift is closed (row_version 2, a new copy): it carries no ledger rows, balances do not change.
        push($node, [shiftDoc($node, $shift, id7(), $cashier, 2, 'CLOSED', $outbox[$i]++)])->assertJsonPath('results.0.status', 'accepted');
    }

    expect(balanceDifferences(array_map(fn ($p) => $p[0], $products)))->toBe([]);
    foreach ($nodes as $i => $node) {
        foreach ($products as $k => $product) {
            expect((float) hqBalance($node, $product[0]))->toBe($expected[$i][$k]);
        }
    }
    // The balances are per expiry bucket like at the node: sales took 2027-01-31.
    expect(DB::table('stock_balances')->where('location_id', $nodes[0]->location)->where('product_id', $products[0][0])
        ->where('expiry_key', '9999-12-31')->value('base_qty'))->toBe('5.5000');
});

it('stores the balance in the same transaction as the document: a refused document moves nothing', function () {
    $node = syncNode();
    $cashier = makeUser()->id;
    $product = syncProduct();
    $doc = adjustmentDoc($node, $cashier, [[$product[0], '10.0000', null]], 1);
    $doc['payload']['tables'][0]['rows'][0]['reason_id'] = id7();          // unknown reason: the whole document waits

    $result = push($node, [$doc])->json('results.0');

    expect($result['code'])->toBe('missing_reference')
        ->and(DB::table('stock_ledger')->where('product_id', $product[0])->count())->toBe(0)
        ->and(DB::table('stock_balances')->where('product_id', $product[0])->count())->toBe(0);
});

it('shows stock per node in the cashier\'s mixed format and filters by node and category', function () {
    $node = syncNode();
    $other = syncNode();
    $cashier = makeUser()->id;
    $product = syncProduct();
    $box = boxUnit($product);
    $pcs = (string) DB::table('units as u')->join('products as p', 'p.base_unit_id', '=', 'u.id')->where('p.id', $product[0])->value('u.code');
    $category = app(MasterDataWriter::class)->create('categories', ['name' => 'Kategori '.uid()], WriteContext::system());
    app(MasterDataWriter::class)->update('products', $product[0], ['category_id' => $category], WriteContext::system());
    push($node, [adjustmentDoc($node, $cashier, [[$product[0], '38.0000', null]], 1)]);
    push($other, [adjustmentDoc($other, $cashier, [[$product[0], '-26.0000', null]], 1)]);

    $this->actingAs(editor(['hq.access', 'stock.view']));
    $this->get('/stok?category_id='.$category)->assertOk()->assertInertia(fn (Assert $page) => $page->component('stock/index')
        ->has('items.data', 2)
        ->where('items.data', fn ($rows) => collect($rows)->pluck('stock_text')->sort()->values()->all() === ["-1 {$box} 2 {$pcs}", "1 {$box} 14 {$pcs}"]));
    $this->get("/stok?node_id={$node->id}&category_id={$category}")->assertInertia(fn (Assert $page) => $page
        ->has('items.data', 1)->where('items.data.0.base_qty', '38.0000')->where('items.data.0.stock_text', "1 {$box} 14 {$pcs}"));

    $sku = (string) DB::table('products')->where('id', $product[0])->value('sku');
    $this->get('/stok?q='.$sku)->assertInertia(fn (Assert $page) => $page->has('items.data', 2));
});

it('shows the Kartu Stok with opening balance, running balance and totals like the node', function () {
    $node = syncNode();
    $cashier = makeUser()->id;
    $product = syncProduct();
    $shift = id7();
    $sale = id7();
    push($node, [
        shiftDoc($node, $shift, id7(), $cashier),
        adjustmentDoc($node, $cashier, [[$product[0], '20.0000', '2027-01-31']], 2, '2026-10-31 10:00:00.000'),   // before the range
        adjustmentDoc($node, $cashier, [[$product[0], '5.0000', null]], 3, '2026-11-02 01:00:00.000'),
        saleDoc($node, $sale, $shift, $cashier, $product, 4, '8000.0000', '2026-11-03 02:00:00.000'),
    ])->assertOk();

    $this->actingAs(editor(['hq.access', 'stock.view']));
    $this->get("/stok/kartu?product={$product[0]}&node={$node->id}&from=2026-11-01&to=2026-11-30")->assertOk()
        ->assertInertia(fn (Assert $page) => $page->component('stock/card')
            ->where('card.opening', '20.0000')
            ->where('card.total_in', '5.0000')
            ->where('card.total_out', '2.0000')
            ->where('card.closing', '23.0000')
            ->has('card.rows', 2)
            ->where('card.rows.0.doc_label', 'Penyesuaian')
            ->where('card.rows.0.balance', '25.0000')
            ->where('card.rows.1.doc_label', 'Penjualan')
            ->where('card.rows.1.doc_number', 'SL-'.substr($sale, -10))
            ->where('card.rows.1.qty_out', '2.0000')
            ->where('card.rows.1.balance', '23.0000')
            ->where('card.rows.1.occurred_at', '03/11/2026 09:00'));       // branch time (Asia/Jakarta)

    // Up to today the closing balance is the current stock.
    $this->get("/stok/kartu?product={$product[0]}&node={$node->id}&from=2026-01-01&to=".now('Asia/Jakarta')->format('Y-m-d'))
        ->assertInertia(fn (Assert $page) => $page->where('card.closing', hqBalance($node, $product[0])));
    $this->get('/stok/kartu?product='.id7().'&node='.$node->id)->assertNotFound();
});

it('checks balances against the ledger, logs and shows differences, and rebuilds them', function () {
    $node = syncNode();
    $cashier = makeUser()->id;
    $product = syncProduct();
    push($node, [adjustmentDoc($node, $cashier, [[$product[0], '10.0000', null]], 1)]);

    expect(Artisan::call('pos:stock-integrity'))->toBe(0);
    DB::table('stock_balances')->where('product_id', $product[0])->update(['base_qty' => '7.0000']);     // the cache is damaged

    expect(Artisan::call('pos:stock-integrity'))->toBe(1);
    $run = DB::table('stock_integrity_runs')->orderByDesc('id')->first();
    expect($run->trigger_source)->toBe('SCHEDULE')->and((int) $run->mismatch_count)->toBeGreaterThanOrEqual(1)
        ->and($run->mismatches)->toContain($product[0]);

    $this->actingAs(editor(['hq.access']));
    $this->get('/dashboard')->assertInertia(fn (Assert $page) => $page
        ->where('integrity.mismatch_count', (int) $run->mismatch_count)->where('integrity.error', null));

    $this->actingAs(editor(['hq.access', 'stock.view']));
    $this->post('/stok/integrity-check')->assertSessionHasNoErrors();
    expect(DB::table('stock_integrity_runs')->orderByDesc('id')->value('trigger_source'))->toBe('MANUAL');

    expect(Artisan::call('pos:stock-rebuild'))->toBe(0)
        ->and(hqBalance($node, $product[0]))->toBe('10.0000')
        ->and(balanceDifferences([$product[0]]))->toBe([]);
});

it('needs stock.view for the stock pages', function () {
    $this->actingAs(editor(['hq.access']));
    $this->get('/stok')->assertForbidden();
    $this->post('/stok/integrity-check')->assertForbidden();
});
