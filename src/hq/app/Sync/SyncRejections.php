<?php

namespace App\Sync;

use Illuminate\Support\Facades\DB;

/**
 * Documents HQ refused for good (sync_rejections). Never deleted: a person marks one handled (with a note), or it
 * closes by itself when the node sends it again (Kirim ulang) and HQ accepts it. The same document refused again only
 * counts another attempt.
 */
final class SyncRejections
{
    public const HANDLED = 'HANDLED';

    public const ACCEPTED_LATER = 'ACCEPTED_LATER';

    /** @param  array<string, mixed>  $doc  the document as received */
    public function record(SyncNode $node, array $doc, SyncRejection $rejection): void
    {
        $docId = is_string($doc['doc_id'] ?? null) ? substr(strtolower($doc['doc_id']), 0, 64) : '';
        $rowVersion = is_int($doc['row_version'] ?? null) ? $doc['row_version'] : 0;
        $now = NodeTokens::now();
        $payload = json_encode($doc, JSON_UNESCAPED_UNICODE | JSON_INVALID_UTF8_SUBSTITUTE | JSON_PARTIAL_OUTPUT_ON_ERROR) ?: '{}';

        DB::statement(
            'INSERT INTO sync_rejections (node_id, doc_type, doc_id, row_version, outbox_id, doc_number, code, message, payload,
                 attempts, first_rejected_at, last_rejected_at)
             VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, 1, ?, ?) AS incoming
             ON DUPLICATE KEY UPDATE attempts = sync_rejections.attempts + 1, last_rejected_at = incoming.last_rejected_at,
                 code = incoming.code, message = incoming.message, payload = incoming.payload, outbox_id = incoming.outbox_id,
                 doc_number = incoming.doc_number,
                 resolution = NULL, resolved_at = NULL, resolved_by = NULL, resolution_note = NULL',
            [
                $node->id, substr(is_string($doc['doc_type'] ?? null) ? $doc['doc_type'] : '', 0, 30), $docId, $rowVersion,
                is_int($doc['outbox_id'] ?? null) ? $doc['outbox_id'] : null, $this->number($doc), $rejection->reason,
                $rejection->getMessage(), $payload, $now, $now,
            ],
        );
    }

    /** The node sent the document again and HQ took it: its open rejections are closed. */
    public function acceptedLater(SyncNode $node, string $docId): void
    {
        DB::table('sync_rejections')->where('node_id', $node->id)->where('doc_id', strtolower($docId))->whereNull('resolved_at')
            ->update(['resolution' => self::ACCEPTED_LATER, 'resolved_at' => NodeTokens::now(), 'resolution_note' => 'Diterima pusat setelah dikirim ulang.']);
    }

    public function resolve(int $id, string $userId, string $note): bool
    {
        return DB::table('sync_rejections')->where('id', $id)->whereNull('resolved_at')->update([
            'resolution' => self::HANDLED, 'resolved_at' => NodeTokens::now(), 'resolved_by' => $userId, 'resolution_note' => $note,
        ]) === 1;
    }

    public function openCount(): int
    {
        return DB::table('sync_rejections')->whereNull('resolved_at')->count();
    }

    /**
     * The document number of the root row (e.g. TK01-SL-202611-000123), when the payload has one.
     *
     * @param  array<string, mixed>  $doc
     */
    private function number(array $doc): ?string
    {
        $root = DocumentTypes::root(is_string($doc['doc_type'] ?? null) ? $doc['doc_type'] : '');
        foreach (is_array($doc['payload']['tables'] ?? null) ? $doc['payload']['tables'] : [] as $entry) {
            if (is_array($entry) && ($entry['table'] ?? null) === $root && is_array($entry['rows'][0] ?? null)) {
                $number = $entry['rows'][0]['number'] ?? null;

                return is_string($number) ? substr($number, 0, 40) : null;
            }
        }

        return null;
    }
}
