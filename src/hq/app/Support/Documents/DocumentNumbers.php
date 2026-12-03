<?php

namespace App\Support\Documents;

use Carbon\CarbonImmutable;
use Illuminate\Support\Facades\DB;
use RuntimeException;

/**
 * Numbers of HQ documents, same format as the nodes (Pos.Shared DocumentNumber): {HQ}-{TYPE}-{YYYYMM}-{000001},
 * e.g. HQ-PO-202612-000001. The running number restarts every month (display timezone) per type, from HQ's own
 * document_sequences (local, never synced). The upsert locks the (type, period) row until the caller's transaction
 * ends: parallel documents get distinct numbers and a rollback gives the number back.
 */
final class DocumentNumbers
{
    public const PURCHASE_ORDER = 'PO';

    public const PURCHASE_INVOICE = 'FB';

    public const PAYABLE_PAYMENT = 'BH';

    public static function next(string $type, ?CarbonImmutable $utcNow = null): string
    {
        if (DB::transactionLevel() === 0) {
            throw new RuntimeException('Document numbers are taken inside the document transaction.');
        }
        if (! preg_match('/^[A-Z0-9]+$/', $type)) {
            throw new RuntimeException("Invalid document type code '{$type}'.");
        }
        $period = ($utcNow ?? CarbonImmutable::now('UTC'))->setTimezone((string) config('pos.display_timezone'))->format('Ym');
        DB::statement(
            'INSERT INTO document_sequences (doc_type, period, last_number) VALUES (?, ?, 1)
             ON DUPLICATE KEY UPDATE last_number = last_number + 1',
            [$type, $period],
        );
        $number = (int) DB::table('document_sequences')->where('doc_type', $type)->where('period', $period)->value('last_number');

        return self::hqCode().'-'.$type.'-'.$period.'-'.str_pad((string) $number, 6, '0', STR_PAD_LEFT);
    }

    private static function hqCode(): string
    {
        $code = (string) config('pos.hq_node_code');

        return preg_match('/^[A-Z0-9]+$/', $code) ? $code : 'HQ';
    }
}
