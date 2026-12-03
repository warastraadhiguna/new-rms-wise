<?php

use Illuminate\Support\Facades\DB;

/*
| Tugas 16a at HQ: a submitted stock count (STOCK_COUNT: stock_counts + stock_count_lines as the node stores them) is
| accepted and stored; it moves no stock (the adjustment comes after approval, 16b).
*/

function stockCountDoc(object $node, string $user, array $product, int $outbox = 1): array
{
    $id = id7();

    return [
        'outbox_id' => $outbox, 'doc_type' => 'STOCK_COUNT', 'doc_id' => $id, 'row_version' => 1,
        'occurred_at' => '2026-12-03 03:00:00.000', 'app_version' => '1.0.0',
        'payload' => ['format' => 2, 'node_id' => $node->id, 'tables' => [
            ['table' => 'stock_counts', 'rows' => [['id' => $id, 'node_id' => $node->id, 'number' => 'SO-'.uid(), 'location_id' => $node->location,
                'scope' => 'FULL', 'scope_filter' => null, 'started_at' => '2026-12-03 01:00:00.000', 'submitted_at' => '2026-12-03 03:00:00.000',
                'submitted_by' => $user, 'status' => 'SUBMITTED', 'notes' => 'opname', 'created_by' => $user,
                'created_at' => '2026-12-03 01:00:00.123', 'updated_at' => '2026-12-03 03:00:00.456', 'row_version' => 1]]],
            ['table' => 'stock_count_lines', 'rows' => [
                ['id' => id7(), 'stock_count_id' => $id, 'product_id' => $product[0], 'product_unit_id' => $product[1], 'expiry_date' => null,
                    'system_qty' => '10.0000', 'counted_qty' => '8.0000', 'entered_qty' => '8.0000', 'is_zeroed' => 0,
                    'counted_at' => '2026-12-03 02:00:00.000', 'counted_by' => $user],
            ]],
        ]],
    ];
}

it('stores a submitted stock count from the node without moving stock', function () {
    $node = syncNode();
    $user = makeUser()->id;
    $product = syncProduct();
    $doc = stockCountDoc($node, $user, $product);

    push($node, [$doc])->assertOk()->assertJsonPath('results.0.status', 'accepted');
    push($node, [$doc])->assertJsonPath('results.0.status', 'duplicate');

    expect(DB::table('stock_counts')->where('id', $doc['doc_id'])->value('status'))->toBe('SUBMITTED')
        ->and(DB::table('stock_counts')->where('id', $doc['doc_id'])->value('created_at'))->toBe('2026-12-03 01:00:00.123')
        ->and(DB::table('stock_count_lines')->where('stock_count_id', $doc['doc_id'])->value('counted_qty'))->toBe('8.0000')
        ->and(DB::table('stock_balances')->where('product_id', $product[0])->count())->toBe(0);
});

it('refuses a stock count line that belongs to another count', function () {
    $node = syncNode();
    $user = makeUser()->id;
    $doc = stockCountDoc($node, $user, syncProduct());
    $doc['payload']['tables'][1]['rows'][0]['stock_count_id'] = id7();

    push($node, [$doc])->assertJsonPath('results.0.status', 'rejected')->assertJsonPath('results.0.code', 'foreign_row');
});
