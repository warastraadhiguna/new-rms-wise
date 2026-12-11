<?php

use App\Support\MasterData\MasterDataWriter;
use App\Support\MasterData\WriteContext;
use App\Sync\NodeTokens;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Str;
use Illuminate\Testing\TestResponse;

/* Helpers for the sync API and the dashboard: a node with a token, HQ products, node documents in the push format. */

function id7(): string
{
    return (string) Str::uuid7();
}

/** A store node with its own branch, a DISPLAY location and a sync token. */
function syncNode(bool $active = true): object
{
    $writer = app(MasterDataWriter::class);
    $ctx = WriteContext::system();
    $branch = newBranch();
    $node = $writer->create('nodes', ['branch_id' => $branch, 'code' => 'T'.substr(uid(), -8), 'name' => 'Toko Sinkron', 'type' => 'STORE', 'is_active' => $active], $ctx);
    $location = $writer->create('locations', ['node_id' => $node, 'code' => 'DISPLAY', 'name' => 'Display', 'type' => 'DISPLAY', 'is_sellable' => true], $ctx);

    return (object) ['id' => $node, 'branch' => $branch, 'location' => $location, 'token' => app(NodeTokens::class)->create($node, null)];
}

/** A product with its base unit at HQ: [product id, product unit id]. */
function syncProduct(): array
{
    $writer = app(MasterDataWriter::class);
    $ctx = WriteContext::system();
    $unit = $writer->create('units', ['code' => uid('U'), 'name' => 'Satuan'], $ctx);
    $product = $writer->create('products', ['sku' => uid('SKU'), 'name' => 'Barang Sinkron', 'base_unit_id' => $unit, 'status' => 'ACTIVE'], $ctx);

    return [$product, $writer->create('product_units', ['product_id' => $product, 'unit_id' => $unit, 'conversion' => '1', 'is_default_sale' => true], $ctx)];
}

function cashMethod(): string
{
    return (string) (DB::table('payment_methods')->where('code', 'CASH')->value('id')
        ?? app(MasterDataWriter::class)->create('payment_methods', ['code' => 'CASH', 'name' => 'TUNAI', 'is_cash' => true], WriteContext::system()));
}

/** HQ approves a PC of the node (Tugas 18b: devices are HQ's rows, never pushed by the node). Nothing when it exists. */
function syncDevice(object $node, string $device): void
{
    if (DB::table('devices')->where('id', $device)->exists()) {
        return;
    }
    $activation = id7();
    DB::table('device_activations')->insert(['id' => $activation, 'node_id' => $node->id, 'name' => 'Kasir PC 1', 'type' => 'CASHIER_PC',
        'fingerprint' => 'FP-'.$device, 'requested_at' => '2026-11-22 00:00:00.000']);
    // The test picks the device id (the writer makes its own), so the row goes in directly.
    DB::table('devices')->insert(['id' => $device, 'node_id' => $node->id, 'activation_id' => $activation, 'name' => 'Kasir PC 1',
        'type' => 'CASHIER_PC', 'fingerprint' => 'FP-'.$device, 'public_key' => '', 'status' => 'ACTIVE', 'version' => 1]);
}

function shiftDoc(object $node, string $shift, string $device, string $cashier, int $rowVersion = 1, string $status = 'OPEN', int $outbox = 1, bool $deviceAtHq = true): array
{
    if ($deviceAtHq) {
        syncDevice($node, $device);
    }

    return [
        'outbox_id' => $outbox, 'doc_type' => 'CASHIER_SHIFT', 'doc_id' => $shift, 'row_version' => $rowVersion,
        'occurred_at' => '2026-11-22 01:00:00.000', 'app_version' => '1.0.0',
        'payload' => ['format' => 2, 'node_id' => $node->id, 'tables' => [
            ['table' => 'cashier_shifts', 'rows' => [['id' => $shift, 'node_id' => $node->id, 'number' => 'SH-'.substr($shift, -8),
                'device_id' => $device, 'cashier_id' => $cashier, 'opened_at' => '2026-11-22 01:00:00.000',
                'closed_at' => $status === 'CLOSED' ? '2026-11-22 09:00:00.000' : null, 'opening_cash' => '100000.0000',
                'status' => $status, 'row_version' => $rowVersion]]],
        ]],
    ];
}

function saleDoc(object $node, string $sale, string $shift, string $cashier, array $product, int $outbox = 2, string $total = '8000.0000', string $soldAt = '2026-11-22 02:00:00.000'): array
{
    $line = id7();

    return [
        'outbox_id' => $outbox, 'doc_type' => 'SALE', 'doc_id' => $sale, 'row_version' => 1,
        'occurred_at' => '2026-11-22 02:00:00.000', 'app_version' => '1.0.0',
        'payload' => ['format' => 2, 'node_id' => $node->id, 'tables' => [
            ['table' => 'sales', 'rows' => [['id' => $sale, 'node_id' => $node->id, 'number' => 'SL-'.substr($sale, -10), 'shift_id' => $shift,
                'customer_id' => null, 'sold_at' => $soldAt, 'subtotal' => $total, 'discount_amount' => '0.0000',
                'tax_amount' => '0.0000', 'rounding_amount' => '0.0000', 'total' => $total, 'credit_amount' => '0.0000',
                'due_date' => null, 'created_by' => $cashier]]],
            ['table' => 'sale_lines', 'rows' => [['id' => $line, 'sale_id' => $sale, 'line_no' => 1, 'product_id' => $product[0],
                'product_unit_id' => $product[1], 'location_id' => $node->location, 'qty' => '2.0000', 'conversion' => '1.0000',
                'base_qty' => '2.0000', 'unit_price' => '4000.0000', 'discount_amount' => '0.0000', 'line_total' => $total]]],
            ['table' => 'sale_payments', 'rows' => [['id' => id7(), 'sale_id' => $sale, 'payment_method_id' => cashMethod(),
                'amount' => $total, 'tendered' => '10000.0000', 'change_given' => '2000.0000']]],
            ['table' => 'stock_ledger', 'rows' => [['id' => id7(), 'node_id' => $node->id, 'location_id' => $node->location,
                'product_id' => $product[0], 'expiry_date' => '2027-01-31', 'base_qty' => '-2.0000', 'doc_type' => 'SALE',
                'doc_id' => $sale, 'doc_line_id' => $line, 'occurred_at' => $soldAt]]],
        ]],
    ];
}

function push(object $node, array $documents): TestResponse
{
    return test()->withToken($node->token)->postJson('/api/v1/sync/push', ['documents' => $documents]);
}

function voidDoc(object $node, string $sale, string $cashier, int $outbox): array
{
    $reason = (string) (DB::table('reasons')->where('type', 'SALE_VOID')->whereNull('deleted_at')->value('id')
        ?? app(MasterDataWriter::class)->create('reasons', ['type' => 'SALE_VOID', 'name' => 'Salah input'], WriteContext::system()));
    $id = id7();

    return [
        'outbox_id' => $outbox, 'doc_type' => 'SALE_VOID', 'doc_id' => $id, 'row_version' => 1,
        'occurred_at' => now('UTC')->format('Y-m-d H:i:s.v'), 'app_version' => '1.0.0',
        'payload' => ['format' => 2, 'node_id' => $node->id, 'tables' => [
            ['table' => 'sale_voids', 'rows' => [['id' => $id, 'node_id' => $node->id, 'sale_id' => $sale, 'reason_id' => $reason,
                'voided_at' => now('UTC')->format('Y-m-d H:i:s.v'), 'created_by' => $cashier]]],
        ]],
    ];
}

/**
 * A stock adjustment of the node: one line per [product id, qty, expiry|null] at the node's DISPLAY location.
 *
 * @param  list<array{0: string, 1: string, 2: ?string}>  $lines
 */
function adjustmentDoc(object $node, string $cashier, array $lines, int $outbox, string $at = '2026-11-22 01:30:00.000'): array
{
    $reason = (string) (DB::table('reasons')->where('type', 'ADJUSTMENT')->whereNull('deleted_at')->value('id')
        ?? app(MasterDataWriter::class)->create('reasons', ['type' => 'ADJUSTMENT', 'name' => 'Saldo awal'], WriteContext::system()));
    $id = id7();
    $docLines = [];
    $ledger = [];
    foreach ($lines as [$product, $qty, $expiry]) {
        $line = id7();
        $docLines[] = ['id' => $line, 'stock_adjustment_id' => $id, 'product_id' => $product, 'expiry_date' => $expiry, 'base_qty' => $qty];
        $ledger[] = ['id' => id7(), 'node_id' => $node->id, 'location_id' => $node->location, 'product_id' => $product,
            'expiry_date' => $expiry, 'base_qty' => $qty, 'doc_type' => 'ADJUSTMENT', 'doc_id' => $id, 'doc_line_id' => $line, 'occurred_at' => $at];
    }

    return [
        'outbox_id' => $outbox, 'doc_type' => 'STOCK_ADJUSTMENT', 'doc_id' => $id, 'row_version' => 1, 'occurred_at' => $at,
        'app_version' => '1.0.0',
        'payload' => ['format' => 2, 'node_id' => $node->id, 'tables' => [
            ['table' => 'stock_adjustments', 'rows' => [['id' => $id, 'node_id' => $node->id, 'number' => 'ADJ-'.substr($id, -10),
                'location_id' => $node->location, 'reason_id' => $reason, 'adjusted_at' => $at, 'created_by' => $cashier]]],
            ['table' => 'stock_adjustment_lines', 'rows' => $docLines],
            ['table' => 'stock_ledger', 'rows' => $ledger],
        ]],
    ];
}

/** HQ stock_balances minus SUM(stock_ledger), per bucket, for some products: [] when they agree. */
function balanceDifferences(array $productIds): array
{
    return DB::select(
        'SELECT x.location_id, x.product_id, x.expiry_key, SUM(x.b) AS balance, SUM(x.l) AS ledger FROM (
             SELECT location_id, product_id, expiry_key, base_qty AS b, 0 AS l FROM stock_balances WHERE product_id IN ('.implode(',', array_fill(0, count($productIds), '?')).")
             UNION ALL
             SELECT location_id, product_id, COALESCE(expiry_date, DATE '9999-12-31'), 0, base_qty FROM stock_ledger WHERE product_id IN (".implode(',', array_fill(0, count($productIds), '?')).')
         ) x GROUP BY x.location_id, x.product_id, x.expiry_key HAVING SUM(x.b) <> SUM(x.l)',
        [...$productIds, ...$productIds],
    );
}
