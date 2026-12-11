<?php

namespace App\Sync;

use Illuminate\Support\Facades\DB;

/** Columns of the synced tables as MySQL knows them, without generated columns (never sent, never written). */
final class SyncSchema
{
    /** HQ-owned master data and HQ documents for nodes (Part B: purchase orders, sent ones only), in an order that is safe for foreign keys (docs/sync-contract.md). */
    public const MASTER_TABLES = [
        'entities', 'branches', 'nodes', 'locations', 'roles', 'users', 'user_roles', 'devices', 'units', 'categories', 'brands',
        'products', 'product_units', 'product_barcodes', 'prices', 'promotions', 'contacts', 'sales_reps',
        'supplier_products', 'payment_methods', 'reasons', 'expense_types', 'settings',
        'purchase_orders', 'purchase_order_lines', 'stock_count_approvals',
    ];

    /** Master tables with a branch_id: a node only gets the global rows and those of its own branch. */
    public const BRANCH_FILTERED = ['prices', 'settings', 'promotions'];

    /** Columns a node never receives: purchase prices stay at HQ (docs/decisions.md, Tahap 2 / 9a). */
    public const HIDDEN_FROM_NODES = ['purchase_order_lines' => ['unit_price']];

    /** @var array<string, list<string>> */
    private array $columns = [];

    /** @var array<string, list<array{column: string, table: string, key: string}>> */
    private array $foreignKeys = [];

    /**
     * The table's foreign keys: column → referenced table and column.
     *
     * @return list<array{column: string, table: string, key: string}>
     */
    public function foreignKeys(string $table): array
    {
        if (! isset($this->foreignKeys[$table])) {
            $this->foreignKeys[$table] = array_values(array_map(
                function (object $r) {
                    $v = (array) $r;

                    return ['column' => (string) $v['col'], 'table' => (string) $v['ref_table'], 'key' => (string) $v['ref_col']];
                },
                DB::select(
                    'SELECT COLUMN_NAME AS col, REFERENCED_TABLE_NAME AS ref_table, REFERENCED_COLUMN_NAME AS ref_col
                     FROM information_schema.KEY_COLUMN_USAGE
                     WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = ? AND REFERENCED_TABLE_NAME IS NOT NULL
                     ORDER BY COLUMN_NAME',
                    [$table],
                ),
            ));
        }

        return $this->foreignKeys[$table];
    }

    /** @return list<string> */
    public function columns(string $table): array
    {
        if (! isset($this->columns[$table])) {
            $this->columns[$table] = array_values(array_map(
                fn (object $c) => (string) ((array) $c)['name'],
                DB::select(
                    "SELECT COLUMN_NAME AS name FROM information_schema.COLUMNS
                     WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = ? AND EXTRA NOT LIKE '%VIRTUAL GENERATED%' AND EXTRA NOT LIKE '%STORED GENERATED%'
                     ORDER BY ORDINAL_POSITION",
                    [$table],
                ),
            ));
        }

        return $this->columns[$table];
    }
}
