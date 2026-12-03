<?php

use Illuminate\Support\Facades\DB;
use Inertia\Testing\AssertableInertia as Assert;

/*
| Tugas 14: documents HQ refuses for good are kept (never deleted) on "Dokumen Gagal Sinkron" and marked handled with a
| note; documents that point at master data HQ does not have yet are refused with a clear reason and may be retried.
*/

it('refuses a document with a master row HQ does not know yet as retryable, naming what is missing', function () {
    $node = syncNode();
    $cashier = makeUser()->id;
    $shift = id7();
    push($node, [shiftDoc($node, $shift, id7(), $cashier)]);
    $unknownProduct = id7();

    $result = push($node, [saleDoc($node, id7(), $shift, $cashier, [$unknownProduct, id7()], 2)])->json('results.0');

    expect($result)->toMatchArray(['status' => 'rejected', 'code' => 'missing_reference', 'retry' => true])
        ->and($result['message'])->toContain("barang {$unknownProduct}")->toContain('sale_lines.product_id')
        ->and(DB::table('sync_rejections')->where('node_id', $node->id)->count())->toBe(0);       // not a permanent failure
});

it('refuses a sale on a device HQ does not know (not in the document) as retryable', function () {
    $node = syncNode();
    $cashier = makeUser()->id;
    $shift = shiftDoc($node, id7(), id7(), $cashier);
    $device = $shift['payload']['tables'][1]['rows'][0]['device_id'];
    array_shift($shift['payload']['tables']);                     // the device row is missing from the document

    $result = push($node, [$shift])->json('results.0');

    expect($result)->toMatchArray(['code' => 'missing_reference', 'retry' => true])
        ->and($result['message'])->toContain("perangkat {$device}");
});

it('keeps permanent refusals once per document, counts attempts and closes them when accepted later', function () {
    $node = syncNode();
    $other = syncNode();
    $cashier = makeUser()->id;
    $doc = shiftDoc($node, id7(), id7(), $cashier);
    $doc['payload']['tables'][1]['rows'][0]['node_id'] = $other->id;            // claims another node

    push($node, [$doc])->assertJsonPath('results.0.code', 'foreign_node');
    push($node, [$doc])->assertJsonPath('results.0.code', 'foreign_node');

    $row = DB::table('sync_rejections')->where('node_id', $node->id)->where('doc_id', $doc['doc_id'])->first();
    expect($row)->not->toBeNull()
        ->and((int) $row->attempts)->toBe(2)
        ->and($row->code)->toBe('foreign_node')
        ->and($row->doc_type)->toBe('CASHIER_SHIFT')
        ->and($row->doc_number)->toBe('SH-'.substr($doc['doc_id'], -8))
        ->and(json_decode($row->payload, true)['doc_id'])->toBe($doc['doc_id'])
        ->and($row->resolved_at)->toBeNull();

    // Fixed at the node and sent again: accepted, the refusal closes by itself.
    $doc['payload']['tables'][1]['rows'][0]['node_id'] = $node->id;
    push($node, [$doc])->assertJsonPath('results.0.status', 'accepted');
    $closed = DB::table('sync_rejections')->where('id', $row->id)->first();
    expect($closed->resolution)->toBe('ACCEPTED_LATER')->and($closed->resolved_at)->not->toBeNull();
});

it('lists refused documents, shows the payload and marks them handled with a required note', function () {
    $node = syncNode();
    $doc = shiftDoc($node, id7(), id7(), makeUser()->id);
    $doc['doc_type'] = 'GIFT_CARD';
    push($node, [$doc])->assertJsonPath('results.0.code', 'unknown_doc_type');
    $id = (int) DB::table('sync_rejections')->where('doc_id', $doc['doc_id'])->value('id');
    $admin = editor(['hq.access', 'sync.manage']);
    $this->actingAs($admin);

    $this->get('/sinkron/gagal?node_id='.$node->id)->assertOk()->assertInertia(fn (Assert $page) => $page
        ->component('sync/rejections')->has('items.data', 1)->where('items.data.0.code', 'unknown_doc_type')
        ->where('items.data.0.doc_type', 'GIFT_CARD')->where('items.data.0.resolution', null));
    $this->get("/sinkron/gagal/{$id}")->assertOk()->assertInertia(fn (Assert $page) => $page
        ->component('sync/rejection')->where('rejection.payload', fn (string $p) => str_contains($p, '"doc_type": "GIFT_CARD"')));

    $this->get('/dashboard')->assertInertia(fn (Assert $page) => $page->where('openRejections', fn (int $n) => $n >= 1));

    $this->post("/sinkron/gagal/{$id}/resolve", ['note' => ''])->assertSessionHasErrors(['note' => 'Catatan wajib diisi.']);
    $this->post("/sinkron/gagal/{$id}/resolve", ['note' => 'Versi aplikasi toko lama, sudah diperbarui.'])->assertSessionHasNoErrors();
    $row = DB::table('sync_rejections')->where('id', $id)->first();
    expect($row->resolution)->toBe('HANDLED')->and($row->resolved_by)->toBe($admin->id)
        ->and($row->resolution_note)->toBe('Versi aplikasi toko lama, sudah diperbarui.');
    $this->post("/sinkron/gagal/{$id}/resolve", ['note' => 'Sekali lagi.'])->assertSessionHasErrors('note');

    $this->get('/sinkron/gagal?node_id='.$node->id)->assertInertia(fn (Assert $page) => $page->has('items.data', 0));
    $this->get('/sinkron/gagal?status=resolved&node_id='.$node->id)->assertInertia(fn (Assert $page) => $page->has('items.data', 1));
    expect(DB::table('sync_rejections')->where('id', $id)->exists())->toBeTrue();             // never deleted
});

it('needs sync.manage for refused documents', function () {
    $this->actingAs(editor(['hq.access', 'master.edit']));
    $this->get('/sinkron/gagal')->assertForbidden();
});
