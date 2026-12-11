<?php

use App\Models\User;
use Illuminate\Support\Facades\DB;
use Inertia\Testing\AssertableInertia as Assert;

/*
| Aktivasi perangkat (18b): the node pushes a PC's request (DEVICE_ACTIVATION), HQ approves/rejects/revokes it by
| writing the devices row (master data, version + audit), and only that node pulls its devices.
*/

function activationDoc(object $node, string $id, int $outbox = 1, string $name = 'Kasir Depan'): array
{
    return [
        'outbox_id' => $outbox, 'doc_type' => 'DEVICE_ACTIVATION', 'doc_id' => $id, 'row_version' => 1,
        'occurred_at' => '2026-12-11 01:00:00.000', 'app_version' => '1.0.0',
        'payload' => ['format' => 2, 'node_id' => $node->id, 'tables' => [
            ['table' => 'device_activations', 'rows' => [['id' => $id, 'node_id' => $node->id, 'name' => $name, 'type' => 'CASHIER_PC',
                'fingerprint' => hash('sha256', 'machine-'.$id), 'machine_name' => 'KASIR-01', 'app_version' => '1.0.0',
                'requested_at' => '2026-12-11 01:00:00.000', 'row_version' => 1]]],
        ]],
    ];
}

function deviceManager(): User
{
    return editor(['hq.access', 'device.manage']);
}

it('stores the activation request pushed by the node and lists it as pending', function () {
    $node = syncNode();
    $id = id7();

    push($node, [activationDoc($node, $id)])->assertOk()->assertJsonPath('results.0.status', 'accepted');
    push($node, [activationDoc($node, $id)])->assertJsonPath('results.0.status', 'duplicate');

    expect(DB::table('device_activations')->where('id', $id)->value('machine_name'))->toBe('KASIR-01');

    $this->actingAs(deviceManager())->get("/master-data/nodes/{$node->id}/devices")->assertOk()
        ->assertInertia(fn (Assert $page) => $page->component('master-data/devices')
            ->where('node.id', $node->id)
            ->has('requests', 1)
            ->where('requests.0.id', $id)
            ->where('requests.0.status', 'PENDING')
            ->where('requests.0.type_text', 'PC Kasir')
            ->where('requests.0.requested_at', '2026-12-11 08:00'));       // Asia/Jakarta
});

it('approves a request: an ACTIVE device row with version and audit, pulled only by its node', function () {
    $node = syncNode();
    $other = syncNode();
    $id = id7();
    push($node, [activationDoc($node, $id)])->assertOk();
    $admin = deviceManager();

    $this->actingAs($admin)->post("/master-data/nodes/{$node->id}/devices/{$id}/approve", ['name' => 'Kasir 1'])
        ->assertSessionHasNoErrors();

    $device = DB::table('devices')->where('activation_id', $id)->first();
    expect($device)->not->toBeNull()
        ->and($device->status)->toBe('ACTIVE')
        ->and($device->name)->toBe('Kasir 1')
        ->and($device->node_id)->toBe($node->id)
        ->and($device->approved_by)->toBe($admin->id)
        ->and($device->fingerprint)->toBe(hash('sha256', 'machine-'.$id))
        ->and(versionOf('devices', $device->id))->toBeGreaterThan(0)
        ->and(lastAudit('devices', $device->id)->action)->toBe('CREATE');

    $mine = pulledRows(pullAll($node), 'devices');
    expect(array_column($mine, 'id'))->toContain($device->id)
        ->and(array_unique(array_column($mine, 'node_id')))->toBe([$node->id])
        ->and(array_column(pulledRows(pullAll($other), 'devices'), 'id'))->not->toContain($device->id);

    // Decided once: a second decision is refused.
    $this->actingAs($admin)->post("/master-data/nodes/{$node->id}/devices/{$id}/reject", ['notes' => 'Salah'])
        ->assertSessionHasErrors('device');
    expect(DB::table('devices')->where('activation_id', $id)->count())->toBe(1);
});

it('rejects a request only with a note', function () {
    $node = syncNode();
    $id = id7();
    push($node, [activationDoc($node, $id)])->assertOk();
    $this->actingAs(deviceManager());

    $this->post("/master-data/nodes/{$node->id}/devices/{$id}/reject", ['notes' => ' '])->assertSessionHasErrors('notes');
    expect(DB::table('devices')->where('activation_id', $id)->exists())->toBeFalse();

    $this->post("/master-data/nodes/{$node->id}/devices/{$id}/reject", ['notes' => 'PC bukan milik toko'])->assertSessionHasNoErrors();
    $device = DB::table('devices')->where('activation_id', $id)->first();
    expect($device->status)->toBe('REJECTED')->and($device->notes)->toBe('PC bukan milik toko');
});

it('revokes an active device with a new version the node pulls', function () {
    $node = syncNode();
    $id = id7();
    push($node, [activationDoc($node, $id)])->assertOk();
    $this->actingAs(deviceManager());
    $this->post("/master-data/nodes/{$node->id}/devices/{$id}/approve")->assertSessionHasNoErrors();
    $device = (string) DB::table('devices')->where('activation_id', $id)->value('id');
    expect(DB::table('devices')->where('id', $device)->value('name'))->toBe('Kasir Depan');     // the requested name
    $before = versionOf('devices', $device);

    $this->post("/master-data/nodes/{$node->id}/devices/{$device}/revoke", ['notes' => 'PC hilang'])->assertSessionHasNoErrors();

    expect(DB::table('devices')->where('id', $device)->value('status'))->toBe('REVOKED')
        ->and(versionOf('devices', $device))->toBeGreaterThan($before)
        ->and(lastAudit('devices', $device)->action)->toBe('UPDATE');
    $pulled = collect(pullAll($node, $before))->first(fn ($c) => $c['table'] === 'devices' && $c['row']['id'] === $device);
    expect($pulled['row']['status'])->toBe('REVOKED');

    // Only an active device can be revoked.
    $this->post("/master-data/nodes/{$node->id}/devices/{$device}/revoke")->assertSessionHasErrors('device');
});

it('needs device.manage and the right node', function () {
    $node = syncNode();
    $other = syncNode();
    $id = id7();
    push($node, [activationDoc($node, $id)])->assertOk();

    $this->actingAs(editor());
    $this->get("/master-data/nodes/{$node->id}/devices")->assertForbidden();
    $this->post("/master-data/nodes/{$node->id}/devices/{$id}/approve")->assertForbidden();

    $this->actingAs(deviceManager());
    $this->post("/master-data/nodes/{$other->id}/devices/{$id}/approve")->assertNotFound();
    expect(DB::table('devices')->where('activation_id', $id)->exists())->toBeFalse();
});
