<?php

use App\Models\User;
use App\Support\MasterData\MasterDataWriter;
use App\Support\MasterData\WriteContext;
use App\Support\Purchasing\PurchaseOrders;
use Illuminate\Support\Facades\DB;

/* Helpers for purchasing: suppliers, POs through the web, everything a node pulls, receipts as the node stores them. */

function poSupplier(?int $termDays = 30): string
{
    return app(MasterDataWriter::class)->create('contacts', ['code' => uid('S'), 'name' => 'Supplier '.uid(), 'is_supplier' => true,
        'payment_term_days' => $termDays], WriteContext::system());
}

/** A second unit (BOX of $conversion) for a syncProduct(): its product unit id. */
function extraUnit(array $product, string $conversion = '12'): string
{
    $writer = app(MasterDataWriter::class);
    $unit = $writer->create('units', ['code' => uid('BX'), 'name' => 'Box'], WriteContext::system());

    return $writer->create('product_units', ['product_id' => $product[0], 'unit_id' => $unit, 'conversion' => $conversion, 'sort_order' => 1], WriteContext::system());
}

/**
 * Creates a draft PO through the web as $user (needs purchase.order): its id.
 *
 * @param  list<array{0: string, 1: string, 2: string}>  $lines  [product unit id, qty, price]
 */
function draftPo(object $user, string $supplier, string $node, array $lines, string $date = '2026-12-01'): string
{
    test()->actingAs(User::findOrFail($user->id))->post('/pembelian/po', [
        'supplier_id' => $supplier, 'target_node_id' => $node, 'order_date' => $date, 'expected_date' => null,
        'lines' => array_map(fn (array $l) => ['product_unit_id' => $l[0], 'qty' => $l[1], 'unit_price' => $l[2]], $lines),
    ])->assertSessionHasNoErrors()->assertRedirect();

    return (string) DB::table('purchase_orders')->where('supplier_id', $supplier)->orderByDesc('created_at')->orderByDesc('number')->value('id');
}

/** @return list<array{table: string, version: int, row: array<string, mixed>}> every change the node pulls after $since */
function pullAll(object $node, int $since = 0): array
{
    $changes = [];
    do {
        $page = test()->withToken($node->token)->getJson("/api/v1/sync/pull?since={$since}&limit=1000")->assertOk()->json();
        $changes = array_merge($changes, $page['changes']);
        $since = $page['next_since'];
    } while ($page['has_more']);

    return $changes;
}

/** @return list<array<string, mixed>> the pulled rows of one table */
function pulledRows(array $changes, string $table): array
{
    return array_values(array_map(fn ($c) => $c['row'], array_filter($changes, fn ($c) => $c['table'] === $table)));
}

/** The PO's line ids in line order. */
function poLines(string $po): array
{
    return DB::table('purchase_order_lines')->where('purchase_order_id', $po)->orderBy('line_no')->pluck('id')->map(fn ($id) => (string) $id)->all();
}

function poService(): PurchaseOrders
{
    return app(PurchaseOrders::class);
}
