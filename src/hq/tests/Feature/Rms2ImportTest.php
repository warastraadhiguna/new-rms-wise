<?php

use App\Models\User;
use App\Support\MasterData\MasterDataWriter;
use App\Support\MasterData\WriteContext;
use App\Support\Rms2\Rms2Importer;
use App\Support\Rms2\Rms2Package;
use Illuminate\Http\UploadedFile;
use Illuminate\Support\Facades\Artisan;
use Illuminate\Support\Facades\DB;
use Inertia\Testing\AssertableInertia as Assert;

/*
| Tugas 17b: import of an RMS 2 package (the REAL exporter output, docs/fixtures/rms2-sample.zip, made by the C# test
| against a LocalDB copy of the original schema with dirty data). Dry run changes nothing and reports problems;
| the import maps codes, units, prices, contacts, salesmen, settings and opening costs; importing again updates by the
| old codes without duplicating.
*/

/**
 * The fixture package with unique codes and names for this test (tests share one database), optionally changed.
 *
 * @param  callable(array<string, mixed>): array<string, mixed>|null  $change
 * @return array{path: string, barcode: string, code: callable(string): string, name: callable(string): string}
 */
function rms2Fixture(?callable $change = null): array
{
    $zip = new ZipArchive;
    $zip->open(base_path('../../docs/fixtures/rms2-sample.zip'));
    $files = [];
    for ($i = 0; $i < $zip->numFiles; $i++) {
        $name = (string) $zip->getNameIndex($i);
        $files[basename($name, '.json')] = json_decode((string) $zip->getFromIndex($i), true);
    }
    $zip->close();

    $tag = strtoupper(substr(str_replace('.', '', uniqid('', true)), -8));
    $barcode = '899'.str_pad((string) random_int(0, 9999999999), 10, '0', STR_PAD_LEFT);
    $code = fn (string $c) => $c === '8991002101234' ? $barcode : $tag.'-'.$c;
    $name = fn (?string $n) => $n === null ? null : $n.' '.$tag;
    foreach ($files['products'] as &$p) {
        $p['code'] = $code($p['code']);
        $p['name'] = $name($p['name']);
    }
    foreach ($files['product_units'] as &$u) {
        $u['product_code'] = $code((string) $u['product_code']);
        $u['id'] = (int) $u['id'] + 1000 * random_int(1, 999999);
    }
    foreach ($files['units'] as &$u) {
        $u['name'] = $u['name'] === null ? null : $tag.$u['name'];
    }
    foreach (['brands', 'categories'] as $entity) {
        foreach ($files[$entity] as &$row) {
            $row['name'] = $name($row['name']);
        }
    }
    foreach ($files['contacts'] as &$c) {
        $c['code'] = $tag.'-'.$c['code'];
    }
    foreach ($files['sales_reps'] as &$r) {
        $r['supplier_code'] = $tag.'-'.$r['supplier_code'];
        $r['product_codes'] = array_map($code, $r['product_codes']);
    }
    foreach ($files['purchase_costs'] as &$c) {
        $c['product_code'] = $code($c['product_code']);
    }
    unset($p, $u, $row, $c, $r);
    if ($change !== null) {
        $files = $change($files);
    }

    $path = sys_get_temp_dir().'/rms2-'.$tag.'-'.uniqid().'.zip';
    $out = new ZipArchive;
    $out->open($path, ZipArchive::CREATE);
    foreach ($files as $file => $content) {
        $out->addFromString($file.'.json', (string) json_encode($content));
    }
    $out->close();

    return ['path' => $path, 'barcode' => $barcode, 'code' => $code, 'name' => $name];
}

/** Legacy keys are global by design (one RMS 2 source); each test starts without them. */
function importRms2(string $path, bool $dryRun): array
{
    return app(Rms2Importer::class)->run(Rms2Package::open($path), $dryRun, WriteContext::system());
}

beforeEach(function () {
    DB::table('legacy_keys')->delete();
    // The console import records prices as created by an active OWNER: give this test its own.
    $owner = makeUser(['hq.access']);
    $role = DB::table('roles')->where('code', 'OWNER')->value('id')
        ?? app(MasterDataWriter::class)->create('roles', ['code' => 'OWNER', 'name' => 'Pemilik', 'permissions' => json_encode(['*'])], WriteContext::system());
    app(MasterDataWriter::class)->create('user_roles', ['user_id' => $owner->id, 'role_id' => $role, 'node_id' => null], WriteContext::system());
});

it('dry-runs without changing anything and reports the dirty data', function () {
    $f = rms2Fixture();
    $versionBefore = (int) DB::table('master_version')->value('last_version');

    $report = importRms2($f['path'], true);

    expect(DB::table('products')->where('sku', $f['barcode'])->exists())->toBeFalse()
        ->and((int) DB::table('master_version')->value('last_version'))->toBe($versionBefore)
        ->and(DB::table('legacy_keys')->count())->toBe(0)
        ->and($report['dry_run'])->toBeTrue()
        ->and($report['counts']['barang'])->toBe(['create' => 3, 'update' => 0, 'unchanged' => 0, 'skip' => 2]);
    $messages = collect($report['problems'])->map(fn ($p) => $p['entity'].'|'.$p['code'].'|'.$p['message']);
    expect($messages->first(fn ($m) => str_contains($m, ($f['code'])('SBN01')) && str_contains($m, 'Nama barang kosong')))->not->toBeNull()
        ->and($messages->first(fn ($m) => str_contains($m, ($f['code'])('NOUNIT')) && str_contains($m, 'tanpa satuan')))->not->toBeNull()
        ->and($messages->first(fn ($m) => str_contains($m, ($f['code'])('MIE-002')) && str_contains($m, '-100')))->not->toBeNull()
        ->and($messages->first(fn ($m) => str_contains($m, ($f['code'])('BOXONLY')) && str_contains($m, 'Tidak ada satuan berkonversi 1')))->not->toBeNull()
        ->and($messages->first(fn ($m) => str_contains($m, 'Nama merek kosong')))->not->toBeNull()
        ->and($messages->first(fn ($m) => str_contains($m, 'isPelanggan kosong')))->not->toBeNull()
        ->and($messages->first(fn ($m) => str_contains($m, 'Nama sama dengan barang')))->not->toBeNull();
    $discounts = collect($report['discounts'])->map(fn ($d) => $d['kind'].':'.$d['pct'])->all();
    expect($discounts)->toContain('merek:5.0000')->toContain('barang:2.5000')
        ->and(implode(' ', $report['notes']))->toContain('PPN RMS 2 = 11.0000%')->toContain('poin');
});

it('imports products, units, prices, barcodes, contacts, salesmen, settings and opening costs', function () {
    $f = rms2Fixture();
    importRms2($f['path'], false);

    $mie = DB::table('products')->where('sku', $f['barcode'])->first();
    expect($mie->name)->toBe(($f['name'])('Mie Goreng Spesial'))
        ->and($mie->status)->toBe('ACTIVE')->and((bool) $mie->allow_qty_multiplier)->toBeTrue()->and($mie->shelf_location)->toBe('A1')
        ->and(DB::table('brands')->where('id', $mie->brand_id)->value('name'))->toBe(($f['name'])('Indofood'));
    $units = DB::table('product_units as pu')->join('units as u', 'u.id', '=', 'pu.unit_id')->where('pu.product_id', $mie->id)
        ->orderBy('pu.conversion')->get(['pu.id', 'pu.conversion', 'pu.is_default_sale', 'u.code']);
    expect($units->pluck('conversion')->all())->toBe(['1.0000', '40.0000'])
        ->and((bool) $units[0]->is_default_sale)->toBeTrue()
        ->and($mie->base_unit_id)->toBe(DB::table('product_units')->where('id', $units[0]->id)->value('unit_id'))
        ->and(DB::table('product_barcodes')->where('barcode', $f['barcode'])->value('product_unit_id'))->toBe($units[0]->id)
        ->and(DB::table('prices')->where('product_unit_id', $units[0]->id)->whereNull('branch_id')->value('price'))->toBe('3500.0000')
        ->and(DB::table('prices')->where('product_unit_id', $units[1]->id)->value('price'))->toBe('138000.0000');

    // No unit of conversion 1: PAK (6) becomes the base, DUS 24/6 = 4.
    $box = DB::table('products')->where('sku', ($f['code'])('BOXONLY'))->first();
    expect(DB::table('product_units')->where('product_id', $box->id)->orderBy('conversion')->pluck('conversion')->all())->toBe(['1.0000', '4.0000']);
    $mie2 = DB::table('products')->where('sku', ($f['code'])('MIE-002'))->first();
    expect((bool) $mie2->allow_qty_multiplier)->toBeFalse()
        ->and(DB::table('prices')->whereIn('product_unit_id', DB::table('product_units')->where('product_id', $mie2->id)->pluck('id'))->count())->toBe(0)
        ->and(DB::table('products')->where('sku', ($f['code'])('SBN01'))->exists())->toBeFalse();

    $budi = DB::table('contacts')->where('name', 'Budi')->orderByDesc('version')->first();
    expect((bool) $budi->is_customer)->toBeTrue()->and((bool) $budi->is_supplier)->toBeFalse();
    $supplier = DB::table('contacts')->where('company_name', 'PT Sumber Rejeki')->orderByDesc('version')->first();
    expect((bool) $supplier->is_supplier)->toBeTrue()->and($supplier->bank_account)->toBe('BCA 123');
    $rep = DB::table('sales_reps')->where('supplier_id', $supplier->id)->first();
    expect($rep->name)->toBe('Andi')
        ->and(DB::table('supplier_products')->where('supplier_id', $supplier->id)->where('sales_rep_id', $rep->id)->count())->toBe(2);

    expect(json_decode((string) DB::table('settings')->whereNull('branch_id')->where('setting_key', 'receipt.store_name')->value('setting_value')))->toBe('TOKO LAMA')
        ->and(json_decode((string) DB::table('settings')->whereNull('branch_id')->where('setting_key', 'price_code.map')->value('setting_value'), true)['1'])->toBe('K');
    expect(DB::table('opening_costs')->where('product_id', $mie->id)->value('base_unit_cost'))->toBe('2900.0000')
        ->and(DB::table('opening_costs')->where('product_id', $mie2->id)->value('source_detail'))->toBe('LAST')
        ->and(lastAudit('products', $mie->id)->action)->toBe('CREATE');
});

it('imports the same package again without duplicating, and a newer one updates by the old codes', function () {
    $f = rms2Fixture();
    importRms2($f['path'], false);
    $again = importRms2($f['path'], false);

    expect($again['counts']['barang'])->toBe(['create' => 0, 'update' => 0, 'unchanged' => 3, 'skip' => 2])
        ->and($again['counts']['harga']['create'])->toBe(0)
        ->and(DB::table('products')->where('sku', $f['barcode'])->count())->toBe(1);

    // A newer export: a renamed product and a new price.
    $newer = rms2Fixture();
    // Same legacy codes as the first package (product codes and unit-link ids differ per fixture call, so reuse the first).
    $first = Rms2Package::open($f['path']);
    $zip = new ZipArchive;
    $zip->open($newer['path']);
    $links = $first->rows('product_units');
    foreach ($links as &$u) {
        if ($u['price'] === '3500.0000') {
            $u['price'] = '3700.0000';
        }
    }
    unset($u);
    $original = $first->rows('products');
    foreach ($original as &$p) {
        if ($p['code'] === $f['barcode']) {
            $p['name'] = 'Mie Goreng Spesial BARU';
        }
    }
    unset($p);
    $zip->addFromString('products.json', (string) json_encode($original));
    $zip->addFromString('product_units.json', (string) json_encode($links));
    foreach (['units', 'brands', 'categories', 'contacts', 'sales_reps', 'purchase_costs'] as $entity) {
        $zip->addFromString($entity.'.json', (string) json_encode($first->rows($entity)));
    }
    $zip->close();

    $update = importRms2($newer['path'], false);
    $mie = DB::table('products')->where('sku', $f['barcode'])->first();
    $base = DB::table('product_units')->where('product_id', $mie->id)->where('conversion', '1.0000')->value('id');
    expect($mie->name)->toBe('Mie Goreng Spesial BARU')
        ->and($update['counts']['barang']['update'])->toBe(1)
        ->and($update['counts']['harga']['update'])->toBe(1)
        ->and(DB::table('prices')->where('product_unit_id', $base)->orderBy('effective_from')->pluck('price')->all())->toBe(['3500.0000', '3700.0000'])
        ->and(DB::table('products')->where('sku', $f['barcode'])->count())->toBe(1);
});

it('runs from the web: upload makes a dry run, then import on confirmation', function () {
    $admin = User::findOrFail(makeUser(['hq.access', 'settings.manage', 'master.edit'])->id);
    $f = rms2Fixture();

    $this->actingAs($admin)->post('/pengaturan/import-rms2', ['package' => new UploadedFile($f['path'], 'rms2.zip', 'application/zip', null, true)])
        ->assertSessionHasNoErrors()->assertRedirect();
    $run = DB::table('import_runs')->orderByDesc('id')->first();
    expect($run->status)->toBe('DRY_RUN')->and(DB::table('products')->where('sku', $f['barcode'])->exists())->toBeFalse();
    $this->actingAs($admin)->get('/pengaturan/import-rms2?run='.$run->id)
        ->assertInertia(fn (Assert $p) => $p->component('settings/import-rms2')->where('run.status', 'DRY_RUN')->where('run.report.counts.barang.create', 3));

    $this->actingAs($admin)->post("/pengaturan/import-rms2/{$run->id}/import")->assertSessionHasNoErrors();
    expect(DB::table('import_runs')->where('id', $run->id)->value('status'))->toBe('IMPORTED')
        ->and(DB::table('products')->where('sku', $f['barcode'])->exists())->toBeTrue();
    $this->actingAs($admin)->post("/pengaturan/import-rms2/{$run->id}/import")->assertSessionHasErrors('import');

    $bad = tempnam(sys_get_temp_dir(), 'rms2');
    file_put_contents((string) $bad, 'bukan zip');
    $this->actingAs($admin)->post('/pengaturan/import-rms2', ['package' => new UploadedFile((string) $bad, 'x.zip', 'application/zip', null, true)])
        ->assertSessionHasErrors(['package' => 'File bukan paket zip RMS 2.']);

    $this->actingAs(User::findOrFail(makeUser(['hq.access', 'settings.manage'])->id))->get('/pengaturan/import-rms2')->assertForbidden();
});

it('runs from the console: dry run, then import only with --yes', function () {
    $f = rms2Fixture();
    expect(Artisan::call('pos:import-rms2', ['path' => $f['path'], '--no-interaction' => true]))->toBe(0);
    expect(DB::table('products')->where('sku', $f['barcode'])->exists())->toBeFalse()
        ->and(Artisan::output())->toContain('Tidak diimpor');

    expect(Artisan::call('pos:import-rms2', ['path' => $f['path'], '--yes' => true]))->toBe(0);
    expect(DB::table('products')->where('sku', $f['barcode'])->exists())->toBeTrue()
        ->and(Artisan::output())->toContain('IMPOR');
});
