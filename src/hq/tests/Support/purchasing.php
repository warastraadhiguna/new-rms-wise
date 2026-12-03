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

/** A DAMAGED location for a syncNode(). */
function damagedLocation(object $node): string
{
    return app(MasterDataWriter::class)->create('locations', ['node_id' => $node->id, 'code' => 'RUSAK', 'name' => 'Barang rusak',
        'type' => 'DAMAGED', 'is_sellable' => false], WriteContext::system());
}

/**
 * The node's real GOODS_RECEIPT payload (docs/fixtures/goods-receipt-push.json, written by the C# integration test) with
 * its references mapped to HQ rows and every other id fresh: 6 good (exp 2027-03-31), then 2 good + 1 damaged
 * (exp 2027-06-30) against one PO line.
 *
 * @param  array<string, string>  $refs  node, location, damaged_location, product, product_unit, purchase_order,
 *                                       purchase_order_line, supplier, user
 */
function fixtureReceipt(array $refs, int $outbox = 1): array
{
    $fixture = json_decode((string) file_get_contents(base_path('../../docs/fixtures/goods-receipt-push.json')), true);
    $map = [];
    foreach ($fixture['refs'] as $key => $old) {
        $map[$old] = $refs[$key];
    }
    $json = preg_replace_callback('/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/',
        function (array $m) use (&$map) {
            return $map[$m[0]] ??= id7();
        }, (string) json_encode($fixture['payload']));
    $payload = json_decode((string) $json, true);
    $payload['tables'][0]['rows'][0]['number'] = 'TB-'.uid();
    $docId = $payload['tables'][0]['rows'][0]['id'];

    return ['outbox_id' => $outbox, 'doc_type' => 'GOODS_RECEIPT', 'doc_id' => $docId, 'row_version' => 1,
        'occurred_at' => '2026-12-03 01:00:00.000', 'app_version' => '1.0.0', 'payload' => $payload];
}

/** A sent PO of one line (10 of the product's base unit) for $node, and the refs fixtureReceipt() needs. */
function sentPoWithRefs(object $user, object $node, ?string $damaged = null): array
{
    $product = syncProduct();
    $supplier = poSupplier();
    $po = draftPo($user, $supplier, $node->id, [[$product[1], '10', '1500']]);
    test()->post("/pembelian/po/{$po}/send")->assertSessionHasNoErrors();

    return ['node' => $node->id, 'location' => $node->location, 'damaged_location' => $damaged ?? damagedLocation($node),
        'product' => $product[0], 'product_unit' => $product[1], 'purchase_order' => $po, 'purchase_order_line' => poLines($po)[0],
        'supplier' => $supplier, 'user' => $user->id];
}

/** Global setting (created or updated through the master data writer). */
function setGlobalSetting(string $key, mixed $value): void
{
    $writer = app(MasterDataWriter::class);
    $id = DB::table('settings')->whereNull('branch_id')->where('setting_key', $key)->value('id');
    $id === null
        ? $writer->create('settings', ['branch_id' => null, 'setting_key' => $key, 'setting_value' => json_encode($value)], WriteContext::system())
        : $writer->update('settings', (string) $id, ['setting_value' => json_encode($value)], WriteContext::system());
}
