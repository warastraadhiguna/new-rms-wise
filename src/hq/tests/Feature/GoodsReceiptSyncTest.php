<?php

use Illuminate\Support\Facades\DB;
use Inertia\Testing\AssertableInertia as Assert;

/*
| Tugas 15b at HQ: the node's goods receipt (its real payload, docs/fixtures/goods-receipt-push.json) is accepted, moves
| HQ's stock balances, and shows on the PO as received (good + damaged); a receipt for another node's PO is refused.
*/

it('accepts the node goods receipt and shows it on the PO with damaged goods and the remaining quantity', function () {
    $user = makeUser(['hq.access', 'purchase.view', 'purchase.order', 'stock.view']);
    $node = syncNode();
    $refs = sentPoWithRefs($user, $node);
    $doc = fixtureReceipt($refs);

    push($node, [$doc])->assertOk()->assertJsonPath('results.0.status', 'accepted');
    push($node, [$doc])->assertJsonPath('results.0.status', 'duplicate');

    // created_at (DEFAULT CURRENT_TIMESTAMP at the node) arrives exactly as the node stored it.
    $nodeCreated = $doc['payload']['tables'][0]['rows'][0]['created_at'];
    expect($nodeCreated)->not->toBeNull()
        ->and(DB::table('goods_receipts')->where('id', $doc['doc_id'])->value('created_at'))->toBe($nodeCreated);

    $line = poService()->lines($refs['purchase_order'])[0];
    expect($line['received_qty'])->toBe('9.0000')
        ->and($line['damaged_qty'])->toBe('1.0000')
        ->and($line['remaining_qty'])->toBe('1.0000')
        ->and(poService()->receiveState($refs['purchase_order']))->toBe('PARTIAL');
    expect((string) DB::table('stock_balances')->where('location_id', $refs['location'])->where('product_id', $refs['product'])->sum('base_qty'))
        ->toBe('8.0000')
        ->and((string) DB::table('stock_balances')->where('location_id', $refs['damaged_location'])->where('product_id', $refs['product'])->sum('base_qty'))
        ->toBe('1.0000')
        ->and(balanceDifferences([$refs['product']]))->toBe([]);

    $this->get("/pembelian/po/{$refs['purchase_order']}")->assertInertia(fn (Assert $p) => $p->has('receipts', 1));
    $this->get("/stok/kartu?product={$refs['product']}&node={$node->id}&from=2026-12-01&to=2026-12-31")
        ->assertInertia(fn (Assert $p) => $p->where('card.rows', fn ($rows) => collect($rows)->contains(fn ($r) => $r['doc_label'] === 'Terima Barang')));
});

it('refuses for good a receipt against a PO sent to another node', function () {
    $user = makeUser(['hq.access', 'purchase.view', 'purchase.order']);
    $target = syncNode();
    $other = syncNode();
    $refs = sentPoWithRefs($user, $target);
    $refs['node'] = $other->id;
    $refs['location'] = $other->location;
    $refs['damaged_location'] = damagedLocation($other);

    push($other, [fixtureReceipt($refs)])->assertOk()
        ->assertJsonPath('results.0.status', 'rejected')
        ->assertJsonPath('results.0.code', 'foreign_po')
        ->assertJsonPath('results.0.retry', false);
    expect(poService()->receiveState($refs['purchase_order']))->toBe('NONE')
        ->and(DB::table('sync_rejections')->where('node_id', $other->id)->where('code', 'foreign_po')->count())->toBe(1);
});

it('lets a receipt wait (retry) while HQ does not know its PO', function () {
    $user = makeUser(['hq.access', 'purchase.view', 'purchase.order']);
    $node = syncNode();
    $refs = sentPoWithRefs($user, $node);
    $refs['purchase_order'] = id7();
    $refs['purchase_order_line'] = id7();

    push($node, [fixtureReceipt($refs)])->assertOk()
        ->assertJsonPath('results.0.code', 'missing_reference')
        ->assertJsonPath('results.0.retry', true);
});
