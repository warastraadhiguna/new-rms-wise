<?php

use App\Models\User;
use Carbon\CarbonImmutable;
use Illuminate\Support\Facades\DB;
use Inertia\Testing\AssertableInertia as Assert;

/*
| Tugas 16c at HQ: the pushed stock adjustments (manual Penyesuaian Stok, number PS) listed per node, reason and period
| with their lines, for supervision; they move HQ's stock and show on the Kartu Stok.
*/

it('lists pushed adjustments per node, reason and period with their lines', function () {
    $viewer = User::findOrFail(makeUser(['hq.access', 'stock.view'])->id);
    $node = syncNode();
    $other = syncNode();
    $cashier = makeUser()->id;
    $product = syncProduct();
    $today = CarbonImmutable::now((string) config('pos.display_timezone'));
    $at = $today->setTime(10, 0)->utc()->format('Y-m-d H:i:s.v');

    $doc = adjustmentDoc($node, $cashier, [[$product[0], '-3.0000', null]], 1, $at);
    $doc['payload']['tables'][0]['rows'][0]['notes'] = 'Kemasan bocor';
    push($node, [$doc])->assertJsonPath('results.0.status', 'accepted');
    push($other, [adjustmentDoc($other, $cashier, [[$product[0], '5.0000', null]], 1, $at)])->assertJsonPath('results.0.status', 'accepted');
    $reason = (string) DB::table('stock_adjustments')->where('id', $doc['doc_id'])->value('reason_id');

    $this->actingAs($viewer)->get('/stok/penyesuaian?node_id='.$node->id.'&reason_id='.$reason)
        ->assertInertia(fn (Assert $p) => $p->component('stock/adjustments')
            ->has('adjustments.data', 1)->where('adjustments.data.0.notes', 'Kemasan bocor')
            ->where('adjustments.data.0.lines.0.base_qty', '-3.0000')->where('filters.to', $today->format('Y-m-d')));
    $this->actingAs($viewer)->get('/stok/penyesuaian?node_id='.$node->id.'&from=2020-01-01&to=2020-01-31')
        ->assertInertia(fn (Assert $p) => $p->has('adjustments.data', 0));
    expect((string) DB::table('stock_balances')->where('location_id', $node->location)->where('product_id', $product[0])->sum('base_qty'))
        ->toBe('-3.0000');

    $this->actingAs(User::findOrFail(makeUser(['hq.access'])->id))->get('/stok/penyesuaian')->assertForbidden();
});
