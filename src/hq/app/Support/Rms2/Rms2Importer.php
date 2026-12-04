<?php

namespace App\Support\Rms2;

use App\Auth\OwnerGuard;
use App\Support\Catalog\ProductCatalog;
use App\Support\Decimal;
use App\Support\MasterData\CodeGenerator;
use App\Support\MasterData\MasterDataWriter;
use App\Support\MasterData\WriteContext;
use Brick\Math\RoundingMode;
use Carbon\CarbonImmutable;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\ValidationException;
use Throwable;

/**
 * Imports an RMS 2 package into HQ master data (Tugas 17b), always through MasterDataWriter (version + audit).
 * A DRY RUN performs exactly the same import inside a transaction and rolls it back, so its report is what the real
 * import will do. Idempotent: every row is found again through legacy_keys (RMS 2's own code), or adopted when a row
 * with the same natural key already exists (unit code, product SKU, contact code), so importing the same or a newer
 * package updates instead of duplicating.
 *
 * Rules (docs/decisions.md): noBarang -> sku (and the base unit's barcode when it looks like one); the unit with
 * conversion 1 is the base unit (none: the smallest one becomes base and the others are divided by it; more than one:
 * the default/first, reported); hargaJual -> a new global price from the import day when it differs; isPelanggan ->
 * customer or supplier; company -> receipt settings and price_code.map; purchase cost -> opening_costs per base unit.
 * Discounts (brand, diskonKe2) are NOT imported, only listed.
 */
final class Rms2Importer
{
    public const SOURCE = 'RMS2';

    private const DECIMAL_UNITS = ['KG', 'KILO', 'GR', 'GRAM', 'ONS', 'L', 'LTR', 'LITER', 'ML', 'M', 'METER', 'CM'];

    /** @var array<string, array{create: int, update: int, unchanged: int, skip: int}> */
    private array $counts = [];

    /** @var list<array{entity: string, code: string, message: string}> */
    private array $problems = [];

    /** @var list<array{kind: string, code: string, name: string, pct: string}> */
    private array $discounts = [];

    /** @var list<string> */
    private array $notes = [];

    /** @var array<string, array<string, string>> entity => legacy code => our id */
    private array $map = [];

    private WriteContext $context;

    private string $today;

    /** Who the prices are created by: the importing user, or (console) an active OWNER. */
    private string $actor;

    public function __construct(private readonly MasterDataWriter $writer) {}

    /**
     * @return array{dry_run: bool, exported_at: ?string, counts: array<string, array{create: int, update: int, unchanged: int, skip: int}>,
     *     problems: list<array{entity: string, code: string, message: string}>, discounts: list<array{kind: string, code: string, name: string, pct: string}>,
     *     notes: list<string>}
     */
    public function run(Rms2Package $package, bool $dryRun, WriteContext $context): array
    {
        $this->counts = $this->problems = $this->discounts = $this->notes = $this->map = [];
        $this->context = $context;
        $this->today = ProductCatalog::today();
        $this->actor = $context->userId ?? $this->owner();

        DB::beginTransaction();
        try {
            $this->loadLegacyKeys();
            $units = $this->units($package->rows('units'));
            $brands = $this->brands($package->rows('brands'));
            $categories = $this->categories($package->rows('categories'));
            $contacts = $this->contacts($package->rows('contacts'));
            $products = $this->products($package->rows('products'), $package->rows('product_units'), $units, $brands, $categories);
            $this->salesReps($package->rows('sales_reps'), $contacts, $products);
            $this->company($package->company());
            $this->openingCosts($package->rows('purchase_costs'), $products);
            foreach ($package->manifest['issues'] ?? [] as $issue) {
                if (is_array($issue)) {
                    $this->problem('ekspor', (string) ($issue['key'] ?? ''), (string) ($issue['field'] ?? '').': '.(string) ($issue['message'] ?? ''));
                }
            }
            $dryRun ? DB::rollBack() : DB::commit();
        } catch (Throwable $e) {
            DB::rollBack();
            throw $e;
        }

        return ['dry_run' => $dryRun, 'exported_at' => $package->exportedAt(), 'counts' => $this->counts, 'problems' => $this->problems,
            'discounts' => $this->discounts, 'notes' => $this->notes];
    }

    // ---- entities ------------------------------------------------------------------------------------------------

    /**
     * @param  list<array<string, mixed>>  $rows
     * @return array<string, array{id: string, code: string}> legacy code => unit
     */
    private function units(array $rows): array
    {
        $result = [];
        foreach ($rows as $row) {
            $legacy = (string) ($row['code'] ?? '');
            $name = $this->text($row['name'] ?? null);
            if ($name === null) {
                $this->skip('satuan', $legacy, 'Nama satuan kosong.');

                continue;
            }
            $code = mb_strtoupper(mb_substr(preg_replace('/\s+/', '', $name) ?? $name, 0, 20));
            $values = ['name' => mb_substr($name, 0, 50)];
            $id = $this->find('unit', $legacy) ?? DB::table('units')->where('code', $code)->whereNull('deleted_at')->value('id');
            $id = $this->upsert('units', 'satuan', 'unit', $legacy, $id === null ? null : (string) $id,
                $values + ['code' => $code, 'allow_decimal' => in_array($code, self::DECIMAL_UNITS, true)], $values);
            $result[$legacy] = ['id' => $id, 'code' => (string) DB::table('units')->where('id', $id)->value('code')];
        }

        return $result;
    }

    /**
     * @param  list<array<string, mixed>>  $rows
     * @return array<string, string> legacy code => brand id
     */
    private function brands(array $rows): array
    {
        $result = [];
        foreach ($rows as $row) {
            $legacy = (string) ($row['code'] ?? '');
            $name = $this->text($row['name'] ?? null);
            if ($name === null) {
                $this->skip('merek', $legacy, 'Nama merek kosong.');

                continue;
            }
            if (Decimal::compare($this->dec($row['discount_pct'] ?? null) ?? '0', '0') > 0) {
                $this->discounts[] = ['kind' => 'merek', 'code' => $legacy, 'name' => $name, 'pct' => (string) $this->dec($row['discount_pct'])];
            }
            $id = $this->find('brand', $legacy) ?? DB::table('brands')->where('name', $name)->whereNull('deleted_at')->value('id');
            $result[$legacy] = $this->upsert('brands', 'merek', 'brand', $legacy, $id === null ? null : (string) $id, ['name' => $name], ['name' => $name]);
        }

        return $result;
    }

    /**
     * @param  list<array<string, mixed>>  $rows
     * @return array<string, string>
     */
    private function categories(array $rows): array
    {
        $result = [];
        foreach ($rows as $row) {
            $legacy = (string) ($row['code'] ?? '');
            $name = $this->text($row['name'] ?? null);
            if ($name === null) {
                $this->skip('jenis barang', $legacy, 'Nama jenis barang kosong.');

                continue;
            }
            $id = $this->find('category', $legacy)
                ?? DB::table('categories')->where('name', $name)->whereNull('parent_id')->whereNull('deleted_at')->value('id');
            $result[$legacy] = $this->upsert('categories', 'jenis barang', 'category', $legacy, $id === null ? null : (string) $id,
                ['name' => $name, 'parent_id' => null], ['name' => $name]);
        }

        return $result;
    }

    /**
     * @param  list<array<string, mixed>>  $rows
     * @return array<string, string> legacy code => contact id (suppliers and customers)
     */
    private function contacts(array $rows): array
    {
        $result = [];
        $points = 0;
        foreach ($rows as $row) {
            $legacy = (string) ($row['code'] ?? '');
            $name = $this->text($row['name'] ?? null);
            $isCustomer = $row['is_customer'] ?? null;
            $why = array_filter([
                $name === null ? 'Nama pelanggan/supplier kosong.' : null,
                is_bool($isCustomer) ? null : 'Tidak jelas pelanggan atau supplier (isPelanggan kosong).',
            ]);
            if ($why !== [] || $name === null || ! is_bool($isCustomer)) {
                $this->skip('kontak', $legacy, implode(' ', $why));

                continue;
            }
            $points += (int) ($row['loyalty_points'] ?? 0) > 0 ? 1 : 0;
            $values = [
                'name' => mb_substr($name, 0, 300), 'is_customer' => $isCustomer, 'is_supplier' => ! $isCustomer,
                'company_name' => $this->cut($row['company_name'] ?? null, 200), 'address' => $this->text($row['address'] ?? null),
                'email' => $this->cut($row['email'] ?? null, 200), 'phone' => $this->cut($row['phone'] ?? null, 50),
                'bank_account' => $this->text($row['bank_account'] ?? null), 'is_active' => ($row['is_active'] ?? true) !== false,
            ];
            $id = $this->find('contact', $legacy);
            if ($id === null) {
                $code = mb_substr($legacy, 0, 30);
                $existing = DB::table('contacts')->where('code', $code)->first(['id', 'is_customer', 'is_supplier']);
                if ($existing !== null && (bool) $existing->is_customer === $isCustomer) {
                    $id = (string) $existing->id;                       // the same party was entered at HQ already
                } elseif ($existing !== null || $code === '') {
                    $code = CodeGenerator::next('contacts', 'code', $isCustomer ? 'C' : 'S');
                    $this->notes[] = "Kode kontak {$legacy} sudah dipakai di pusat: diberi kode baru {$code}.";
                }
                $values['code'] = $code;
            }
            $result[$legacy] = $this->upsert('contacts', 'kontak', 'contact', $legacy, $id, $values, array_diff_key($values, ['code' => true]));
        }
        if ($points > 0) {
            $this->notes[] = "{$points} pelanggan punya poin di RMS 2; poin tidak diimpor (dicatat ulang di toko bila perlu).";
        }

        return $result;
    }

    /**
     * @param  list<array<string, mixed>>  $rows
     * @param  list<array<string, mixed>>  $unitRows
     * @param  array<string, array{id: string, code: string}>  $units
     * @param  array<string, string>  $brands
     * @param  array<string, string>  $categories
     * @return array<string, array{id: string, base_factor: string}> legacy code => product (base_factor: RMS 2 units per our base unit)
     */
    private function products(array $rows, array $unitRows, array $units, array $brands, array $categories): array
    {
        $byProduct = [];
        foreach ($unitRows as $u) {
            $byProduct[(string) ($u['product_code'] ?? '')][] = $u;
        }
        $result = [];
        $skus = [];
        $names = [];
        foreach ($rows as $row) {
            $code = trim((string) ($row['code'] ?? ''));
            $name = $this->text($row['name'] ?? null);
            if ($name === null) {
                $this->skip('barang', $code, 'Nama barang kosong.');

                continue;
            }
            if ($code === '' || mb_strlen($code) > 40) {
                $this->skip('barang', $code, 'Kode barang kosong atau lebih dari 40 karakter.');

                continue;
            }
            $key = mb_strtoupper($code);
            if (isset($skus[$key])) {
                $this->skip('barang', $code, "Kode dobel dengan {$skus[$key]} (beda huruf besar/kecil atau spasi).");

                continue;
            }
            $skus[$key] = $code;
            if (isset($names[mb_strtolower($name)])) {
                $this->problem('barang', $code, "Nama sama dengan barang {$names[mb_strtolower($name)]}; tetap diimpor.");
            }
            $names[mb_strtolower($name)] ??= $code;

            $plan = $this->unitPlan($code, $byProduct[$code] ?? [], $units);
            if ($plan === null) {
                continue;
            }
            $second = $this->dec($row['second_discount_pct'] ?? null);
            if ($second !== null && Decimal::compare($second, '0') > 0) {
                $this->discounts[] = ['kind' => 'barang', 'code' => $code, 'name' => $name, 'pct' => $second];
            }
            $shelf = $this->text($row['shelf_location'] ?? null);
            if ($shelf !== null && mb_strlen($shelf) > 40) {
                $this->problem('barang', $code, 'Letak barang lebih dari 40 karakter; dipotong.');
            }
            $values = [
                'name' => mb_substr($name, 0, 200),
                'brand_id' => isset($row['brand_code']) ? ($brands[(string) $row['brand_code']] ?? null) : null,
                'category_id' => isset($row['category_code']) ? ($categories[(string) $row['category_code']] ?? null) : null,
                'status' => ($row['is_active'] ?? true) === false ? 'INACTIVE' : 'ACTIVE',
                'allow_qty_multiplier' => ($row['allow_qty_multiplier'] ?? true) !== false,
                'shelf_location' => $shelf === null ? null : mb_substr($shelf, 0, 40),
            ];
            $id = $this->find('product', $code) ?? DB::table('products')->where('sku', $code)->value('id');
            $id = $this->upsert('products', 'barang', 'product', $code, $id === null ? null : (string) $id,
                $values + ['sku' => $code, 'base_unit_id' => $plan['base']['unit_id'], 'track_expiry' => false], $values);
            $baseUnitId = (string) DB::table('products')->where('id', $id)->value('base_unit_id');
            if ($baseUnitId !== $plan['base']['unit_id']) {
                $this->problem('barang', $code, 'Satuan dasar di RMS 2 berbeda dengan satuan dasar yang sudah ada di pusat; satuan barang ini tidak diubah.');
                $result[$code] = ['id' => $id, 'base_factor' => $plan['factor']];

                continue;
            }
            $this->productUnits($code, $id, $plan);
            $result[$code] = ['id' => $id, 'base_factor' => $plan['factor']];
        }

        return $result;
    }

    /**
     * Valid units of one product and its base unit.
     *
     * @param  list<array<string, mixed>>  $rows
     * @param  array<string, array{id: string, code: string}>  $units
     * @return array{base: array{unit_id: string, legacy: string}, factor: string,
     *     units: list<array{legacy: string, unit_id: string, unit_code: string, conversion: string, price: ?string, is_default: bool}>}|null
     */
    private function unitPlan(string $code, array $rows, array $units): ?array
    {
        $valid = [];
        $seen = [];
        usort($rows, fn ($a, $b) => [(int) ($a['sort_index'] ?? 0), (int) ($a['id'] ?? 0)] <=> [(int) ($b['sort_index'] ?? 0), (int) ($b['id'] ?? 0)]);
        foreach ($rows as $row) {
            $unit = $units[(string) ($row['unit_code'] ?? '')] ?? null;
            $conversion = $this->dec($row['conversion'] ?? null);
            if ($unit === null) {
                $this->problem('barang', $code, 'Satuan tidak dikenal pada satuan barang #'.($row['id'] ?? '?').'; dilewati.');

                continue;
            }
            if ($conversion === null || Decimal::compare($conversion, '0') <= 0) {
                $this->problem('barang', $code, "Konversi {$unit['code']} = ".($conversion ?? 'kosong').'; satuan ini dilewati.');

                continue;
            }
            if (isset($seen[$unit['id']])) {
                $this->problem('barang', $code, "Satuan {$unit['code']} dobel; yang pertama dipakai.");

                continue;
            }
            $seen[$unit['id']] = true;
            $valid[] = ['legacy' => (string) ($row['id'] ?? ''), 'unit_id' => $unit['id'], 'unit_code' => $unit['code'], 'conversion' => $conversion,
                'price' => $this->dec($row['price'] ?? null), 'is_default' => ($row['is_default'] ?? false) === true];
        }
        if ($valid === []) {
            $this->skip('barang', $code, 'Barang tanpa satuan yang valid.');

            return null;
        }
        $ones = array_values(array_filter($valid, fn ($u) => Decimal::compare($u['conversion'], '1') === 0));
        if (count($ones) > 1) {
            $chosen = array_values(array_filter($ones, fn ($u) => $u['is_default']))[0] ?? $ones[0];
            $this->problem('barang', $code, 'Satuan dasar ambigu (lebih dari satu satuan berkonversi 1); dipakai '.$chosen['unit_code'].'.');
            $valid = array_values(array_filter($valid, fn ($u) => $u === $chosen || Decimal::compare($u['conversion'], '1') !== 0));
            $base = $chosen;
        } elseif (count($ones) === 1) {
            $base = $ones[0];
        } else {
            $base = $valid[0];
            foreach ($valid as $u) {
                $base = Decimal::compare($u['conversion'], $base['conversion']) < 0 ? $u : $base;
            }
            $this->problem('barang', $code, "Tidak ada satuan berkonversi 1; {$base['unit_code']} (konversi {$base['conversion']}) jadi satuan dasar dan konversi lain dibagi dengannya.");
        }
        $factor = $base['conversion'];
        foreach ($valid as &$u) {
            $u['conversion'] = Decimal::toString(Decimal::of($u['conversion'])->dividedBy(Decimal::of($factor), 4, RoundingMode::HalfUp));
        }
        unset($u);

        return ['base' => ['unit_id' => $base['unit_id'], 'legacy' => $base['legacy']], 'factor' => $factor, 'units' => $valid];
    }

    /** @param array{base: array{unit_id: string, legacy: string}, factor: string, units: list<array{legacy: string, unit_id: string, unit_code: string, conversion: string, price: ?string, is_default: bool}>} $plan */
    private function productUnits(string $code, string $productId, array $plan): void
    {
        $defaults = array_values(array_filter($plan['units'], fn ($u) => $u['is_default']));
        if (count($defaults) > 1) {
            $this->problem('barang', $code, 'Lebih dari satu satuan default; dipakai '.$defaults[0]['unit_code'].'.');
        }
        $defaultUnit = $defaults[0]['unit_id'] ?? $plan['base']['unit_id'];
        foreach ($plan['units'] as $i => $u) {
            $isBase = $u['unit_id'] === $plan['base']['unit_id'];
            $values = ['conversion' => $isBase ? '1' : $u['conversion'], 'is_default_sale' => $u['unit_id'] === $defaultUnit, 'sort_order' => $i];
            $id = $this->find('product_unit', $u['legacy'])
                ?? DB::table('product_units')->where('product_id', $productId)->where('unit_id', $u['unit_id'])->value('id');
            if ($id !== null && DB::table('product_units')->where('id', $id)->whereNotNull('deleted_at')->exists()) {
                $this->writer->restore('product_units', (string) $id, [], $this->context);
            }
            $puId = $this->upsert('product_units', 'satuan barang', 'product_unit', $u['legacy'], $id === null ? null : (string) $id,
                $values + ['product_id' => $productId, 'unit_id' => $u['unit_id'], 'is_default_purchase' => $isBase], $values);
            $this->price($code, $u['unit_code'], $puId, $u['price']);
            if ($isBase && preg_match('/^\d{8}$|^\d{12,14}$/', $code)) {
                $this->barcode($code, $puId);
            }
        }
    }

    private function price(string $code, string $unitCode, string $productUnitId, ?string $price): void
    {
        if ($price === null || Decimal::compare($price, '0') <= 0) {
            $this->problem('harga', $code, "Harga jual {$unitCode} = ".($price ?? 'kosong').'; harga tidak diimpor.');

            return;
        }
        $now = CarbonImmutable::now('UTC')->format('Y-m-d H:i:s.v');
        $current = DB::table('prices')->where('product_unit_id', $productUnitId)->whereNull('branch_id')->whereNull('deleted_at')
            ->where('min_qty', '1.0000')->where('effective_from', '<=', $now)->orderByDesc('effective_from')->value('price');
        if ($current !== null && Decimal::compare((string) $current, $price) === 0) {
            $this->count('harga', 'unchanged');

            return;
        }
        ProductCatalog::addPrice($this->writer, $productUnitId, $price, '1', $this->today, null, $this->actor, $this->context);
        $this->count('harga', $current === null ? 'create' : 'update');
    }

    /** The console import has no user: prices are created by an active OWNER (prices.created_by is required). */
    private function owner(): string
    {
        $id = DB::table('users as u')
            ->join('user_roles as ur', 'ur.user_id', '=', 'u.id')
            ->join('roles as r', 'r.id', '=', 'ur.role_id')
            ->where('r.code', OwnerGuard::ROLE_CODE)->where('u.is_active', true)
            ->whereNull('u.deleted_at')->whereNull('ur.deleted_at')->whereNull('r.deleted_at')
            ->orderBy('u.username')->value('u.id');
        if ($id === null) {
            throw new \InvalidArgumentException('Belum ada OWNER aktif: jalankan php artisan pos:setup dulu.');
        }

        return (string) $id;
    }

    private function barcode(string $code, string $productUnitId): void
    {
        $owner = DB::table('product_barcodes')->where('barcode', $code)->whereNull('deleted_at')->value('product_unit_id');
        if ($owner === $productUnitId) {
            $this->count('barcode', 'unchanged');

            return;
        }
        if ($owner !== null) {
            $this->problem('barcode', $code, 'Barcode sudah dipakai barang lain di pusat; tidak dipasang.');

            return;
        }
        try {
            ProductCatalog::addBarcode($this->writer, $productUnitId, $code);
            $this->count('barcode', 'create');
        } catch (ValidationException $e) {
            $this->problem('barcode', $code, (string) collect($e->errors())->flatten()->first());
        }
    }

    /**
     * @param  list<array<string, mixed>>  $rows
     * @param  array<string, string>  $contacts
     * @param  array<string, array{id: string, base_factor: string}>  $products
     */
    private function salesReps(array $rows, array $contacts, array $products): void
    {
        foreach ($rows as $row) {
            $legacy = (string) ($row['id'] ?? '');
            $name = $this->text($row['name'] ?? null);
            $supplier = $contacts[(string) ($row['supplier_code'] ?? '')] ?? null;
            if ($name === null || $supplier === null || ! DB::table('contacts')->where('id', $supplier)->where('is_supplier', true)->exists()) {
                $this->skip('salesman', $legacy, $name === null ? 'Nama salesman kosong.' : 'Supplier salesman tidak ada di paket atau bukan supplier.');

                continue;
            }
            $values = ['name' => mb_substr($name, 0, 250), 'phone' => $this->cut($row['phone'] ?? null, 50), 'notes' => $this->text($row['notes'] ?? null),
                'is_active' => ($row['is_active'] ?? true) !== false];
            $repId = $this->upsert('sales_reps', 'salesman', 'sales_rep', $legacy, $this->find('sales_rep', $legacy),
                $values + ['supplier_id' => $supplier], $values + ['supplier_id' => $supplier]);
            foreach (is_array($row['product_codes'] ?? null) ? $row['product_codes'] : [] as $productCode) {
                $product = $products[(string) $productCode]['id'] ?? null;
                if ($product === null) {
                    $this->problem('salesman', $legacy, "Barang {$productCode} tidak diimpor; tidak dihubungkan ke salesman.");

                    continue;
                }
                $existing = DB::table('supplier_products')->where('supplier_id', $supplier)->where('product_id', $product)->first(['id', 'deleted_at', 'sales_rep_id']);
                if ($existing === null) {
                    $this->writer->create('supplier_products', ['supplier_id' => $supplier, 'product_id' => $product, 'sales_rep_id' => $repId], $this->context);
                    $this->count('barang supplier', 'create');
                } elseif ($existing->deleted_at !== null) {
                    $this->writer->restore('supplier_products', (string) $existing->id, ['sales_rep_id' => $repId], $this->context);
                    $this->count('barang supplier', 'update');
                } elseif ($existing->sales_rep_id !== $repId) {
                    $this->writer->update('supplier_products', (string) $existing->id, ['sales_rep_id' => $repId], $this->context);
                    $this->count('barang supplier', 'update');
                } else {
                    $this->count('barang supplier', 'unchanged');
                }
            }
        }
    }

    /** @param array<string, mixed>|null $company */
    private function company(?array $company): void
    {
        if ($company === null) {
            return;
        }
        $settings = [
            'receipt.store_name' => $this->cut($company['name'] ?? null, 100), 'receipt.address' => $this->cut($company['address'] ?? null, 200),
            'receipt.city' => $this->cut($company['city'] ?? null, 100), 'receipt.phone' => $this->cut($company['phone'] ?? null, 50),
            'receipt.footer_1' => $this->cut($company['footer_1'] ?? null, 100), 'receipt.footer_2' => $this->cut($company['footer_2'] ?? null, 100),
            'price_code.map' => is_array($company['price_code'] ?? null) && $company['price_code'] !== [] ? $company['price_code'] : null,
        ];
        foreach ($settings as $key => $value) {
            if ($value === null) {
                continue;
            }
            $json = json_encode($value, JSON_THROW_ON_ERROR | JSON_UNESCAPED_UNICODE);
            $row = DB::table('settings')->whereNull('branch_id')->where('setting_key', $key)->first(['id', 'setting_value', 'deleted_at']);
            if ($row === null) {
                $this->writer->create('settings', ['branch_id' => null, 'setting_key' => $key, 'setting_value' => $json], $this->context);
                $this->count('pengaturan', 'create');
            } elseif ($row->deleted_at !== null) {
                $this->writer->restore('settings', (string) $row->id, ['setting_value' => $json], $this->context);
                $this->count('pengaturan', 'update');
            } elseif (json_decode((string) $row->setting_value, true) !== $value) {
                $this->writer->update('settings', (string) $row->id, ['setting_value' => $json], $this->context);
                $this->count('pengaturan', 'update');
            } else {
                $this->count('pengaturan', 'unchanged');
            }
        }
        $vat = $this->dec($company['vat_pct'] ?? null);
        if ($vat !== null && Decimal::compare($vat, '0') > 0) {
            $this->notes[] = "PPN RMS 2 = {$vat}%: atur status PKP di Pengaturan (tax.pkp) dan isi PPN di setiap faktur pembelian.";
        }
        if (($company['brand_discount'] ?? false) === true) {
            $this->notes[] = 'Diskon merek aktif di RMS 2: lihat daftar diskon dan buat sebagai promosi bila perlu.';
        }
    }

    /**
     * @param  list<array<string, mixed>>  $rows
     * @param  array<string, array{id: string, base_factor: string}>  $products
     */
    private function openingCosts(array $rows, array $products): void
    {
        $now = CarbonImmutable::now('UTC')->format('Y-m-d H:i:s.v');
        foreach ($rows as $row) {
            $code = (string) ($row['product_code'] ?? '');
            $cost = $this->dec($row['cost'] ?? null);
            $product = $products[$code] ?? null;
            if ($product === null || $cost === null || Decimal::compare($cost, '0') < 0) {
                $this->skip('harga pokok awal', $code, $product === null ? 'Barang tidak diimpor.' : 'Harga beli tidak valid.');

                continue;
            }
            // RMS 2 costs are per its smallest unit (conversion 1); our base unit may be a multiple of it.
            $perBase = Decimal::toString(Decimal::of($cost)->multipliedBy(Decimal::of($product['base_factor'])));
            $existing = DB::table('opening_costs')->where('product_id', $product['id'])->first(['id', 'base_unit_cost']);
            if ($existing !== null && Decimal::compare((string) $existing->base_unit_cost, $perBase) === 0) {
                $this->count('harga pokok awal', 'unchanged');

                continue;
            }
            $values = ['base_unit_cost' => $perBase, 'source' => self::SOURCE, 'source_detail' => $this->cut($row['source'] ?? null, 20), 'imported_at' => $now];
            $existing === null
                ? DB::table('opening_costs')->insert($values + ['product_id' => $product['id']])
                : DB::table('opening_costs')->where('id', $existing->id)->update($values);
            $this->writer->auditDocument('opening_costs', $product['id'], $existing === null ? 'CREATE' : 'UPDATE',
                $existing === null ? null : (array) $existing, $values + ['product_id' => $product['id']], $this->context);
            $this->count('harga pokok awal', $existing === null ? 'create' : 'update');
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    /**
     * Create, update (only the changed columns) or leave a master row, and remember its legacy key.
     *
     * @param  array<string, mixed>  $create
     * @param  array<string, mixed>  $update
     */
    private function upsert(string $table, string $label, string $entity, string $legacy, ?string $id, array $create, array $update): string
    {
        if ($id === null) {
            $id = $this->writer->create($table, $create, $this->context);
            $this->count($label, 'create');
        } else {
            $current = (array) DB::table($table)->where('id', $id)->first();
            if (($current['deleted_at'] ?? null) !== null) {
                $this->writer->restore($table, $id, [], $this->context);
            }
            $changed = array_filter($update, fn ($v, $k) => ! $this->same($current[$k] ?? null, $v), ARRAY_FILTER_USE_BOTH);
            if ($changed !== []) {
                $this->writer->update($table, $id, $changed, $this->context);
                $this->count($label, 'update');
            } else {
                $this->count($label, 'unchanged');
            }
        }
        $this->remember($entity, $legacy, $id);

        return $id;
    }

    private function same(mixed $stored, mixed $value): bool
    {
        if (is_bool($value)) {
            return (bool) $stored === $value;
        }
        if (is_string($value) && is_string($stored) && preg_match('/^-?\d+(\.\d+)?$/', $value) && preg_match('/^-?\d+(\.\d+)?$/', $stored)) {
            return Decimal::compare($stored, $value) === 0;
        }

        return ($stored === null ? null : (string) $stored) === ($value === null ? null : (string) $value);
    }

    private function loadLegacyKeys(): void
    {
        foreach (DB::table('legacy_keys')->where('source', self::SOURCE)->get(['entity', 'legacy_code', 'target_id']) as $k) {
            $this->map[(string) $k->entity][(string) $k->legacy_code] = (string) $k->target_id;
        }
    }

    private function find(string $entity, string $legacy): ?string
    {
        return $this->map[$entity][$legacy] ?? null;
    }

    private function remember(string $entity, string $legacy, string $id): void
    {
        if (($this->map[$entity][$legacy] ?? null) === $id || $legacy === '') {
            return;
        }
        DB::table('legacy_keys')->updateOrInsert(['source' => self::SOURCE, 'entity' => $entity, 'legacy_code' => $legacy], ['target_id' => $id]);
        $this->map[$entity][$legacy] = $id;
    }

    /** @param 'create'|'update'|'unchanged'|'skip' $action */
    private function count(string $label, string $action): void
    {
        $this->counts[$label] ??= ['create' => 0, 'update' => 0, 'unchanged' => 0, 'skip' => 0];
        $this->counts[$label][$action]++;
    }

    private function skip(string $label, string $code, string $message): void
    {
        $this->count($label, 'skip');
        $this->problem($label, $code, $message);
    }

    private function problem(string $entity, string $code, string $message): void
    {
        $this->problems[] = ['entity' => $entity, 'code' => $code, 'message' => $message];
    }

    private function text(mixed $value): ?string
    {
        return is_string($value) && trim($value) !== '' ? trim($value) : null;
    }

    private function cut(mixed $value, int $max): ?string
    {
        $text = $this->text($value);

        return $text === null ? null : mb_substr($text, 0, $max);
    }

    private function dec(mixed $value): ?string
    {
        if (! is_string($value) && ! is_int($value)) {
            return null;
        }
        try {
            return Decimal::toString(Decimal::of($value));
        } catch (\InvalidArgumentException) {
            return null;
        }
    }
}
