<?php

use App\Models\User;
use App\Support\MasterData\MasterDataWriter;
use App\Support\MasterData\WriteContext;
use Illuminate\Support\Facades\Artisan;
use Illuminate\Support\Facades\DB;

/*
| Tugas 17 pendahuluan: "Selisih stok opname" (STOCK_COUNT) and "Saldo awal" (OPENING) are system reasons: pos:setup
| makes them (or adopts an older row of that name), they cannot be deleted, their type is fixed, the name can change,
| and the code reaches the nodes with the pull.
*/

it('has both system reasons after pos:setup, once, with their codes', function () {
    expect(Artisan::call('pos:setup', ['--no-interaction' => true]))->toBe(0);
    expect(Artisan::call('pos:setup', ['--no-interaction' => true]))->toBe(0);

    expect(DB::table('reasons')->where('code', 'STOCK_COUNT')->where('type', 'ADJUSTMENT')->count())->toBe(1)
        ->and(DB::table('reasons')->where('code', 'OPENING')->where('type', 'ADJUSTMENT')->count())->toBe(1);

    $node = syncNode();
    $codes = collect(pulledRows(pullAll($node), 'reasons'))->pluck('code')->filter()->values()->all();
    expect($codes)->toContain('STOCK_COUNT')->toContain('OPENING');
});

it('lets admins rename a system reason but not delete it or change its type', function () {
    Artisan::call('pos:setup', ['--no-interaction' => true]);
    $admin = User::findOrFail(makeUser(['hq.access', 'settings.manage'])->id);
    $id = (string) DB::table('reasons')->where('code', 'STOCK_COUNT')->value('id');
    $original = (string) DB::table('reasons')->where('id', $id)->value('name');

    $this->actingAs($admin)->delete("/pengaturan/reasons/{$id}")
        ->assertSessionHasErrors(['delete' => 'Alasan sistem tidak bisa dihapus; namanya boleh diubah.']);
    $this->actingAs($admin)->put("/pengaturan/reasons/{$id}", ['type' => 'RETURN', 'name' => 'Opname'])
        ->assertSessionHasErrors(['type' => 'Alasan sistem: jenisnya tidak bisa diubah, hanya namanya.']);
    $this->actingAs($admin)->put("/pengaturan/reasons/{$id}", ['type' => 'ADJUSTMENT', 'name' => 'Selisih opname '.uid()])->assertSessionHasNoErrors();

    expect(DB::table('reasons')->where('id', $id)->value('code'))->toBe('STOCK_COUNT')
        ->and(DB::table('reasons')->where('id', $id)->value('deleted_at'))->toBeNull()
        ->and(lastAudit('reasons', $id)->action)->toBe('UPDATE');
    app(MasterDataWriter::class)->update('reasons', $id, ['name' => $original], WriteContext::system());

    // An ordinary reason can still be deleted.
    $ordinary = app(MasterDataWriter::class)->create('reasons', ['type' => 'ADJUSTMENT', 'name' => 'Biasa '.uid()],
        WriteContext::system());
    $this->actingAs($admin)->delete("/pengaturan/reasons/{$ordinary}")->assertSessionHasNoErrors();
});
