<?php

namespace App\Support\Devices;

use App\Support\MasterData\MasterDataWriter;
use App\Support\MasterData\WriteContext;
use Carbon\CarbonImmutable;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\ValidationException;

/**
 * Devices of a node (Tugas 18b). A PC asks its node for activation (device_activations, pushed by the node as
 * DEVICE_ACTIVATION); HQ decides by writing the devices row (HQ owns it, pulled by that node only): ACTIVE (approved),
 * REJECTED (with a note), later REVOKED. The node then hands the PC its credential once, and refuses it after a
 * revocation was pulled. Everything through MasterDataWriter (version + audit).
 *
 * @phpstan-type RequestRow array{id: string, name: string, type: string, type_text: string, machine_name: ?string, app_version: ?string,
 *     requested_at: string, device_id: ?string, status: string, status_text: string, notes: ?string, decided_by_name: ?string, decided_at: ?string}
 */
final class Devices
{
    public const PENDING = 'PENDING';

    public const ACTIVE = 'ACTIVE';

    public const REJECTED = 'REJECTED';

    public const REVOKED = 'REVOKED';

    public const STATUS_TEXT = [
        self::PENDING => 'Menunggu persetujuan', self::ACTIVE => 'Aktif', self::REJECTED => 'Ditolak', self::REVOKED => 'Dicabut',
    ];

    public const TYPE_TEXT = ['CASHIER_PC' => 'PC Kasir', 'ADMIN_PC' => 'PC Admin', 'ANDROID' => 'Android', 'NODE_SERVER' => 'PC Server'];

    public function __construct(private readonly MasterDataWriter $writer) {}

    /**
     * Requests of the node, newest first, with HQ's decision.
     *
     * @return list<RequestRow>
     */
    public function forNode(string $nodeId): array
    {
        $tz = (string) config('pos.display_timezone');
        $local = fn (?string $utc) => $utc === null ? null : CarbonImmutable::parse($utc, 'UTC')->setTimezone($tz)->format('Y-m-d H:i');
        $rows = DB::table('device_activations as a')
            ->leftJoin('devices as d', fn ($j) => $j->on('d.activation_id', '=', 'a.id')->whereNull('d.deleted_at'))
            ->leftJoin('users as u', 'u.id', '=', 'd.approved_by')
            ->where('a.node_id', $nodeId)
            ->orderByRaw('d.id IS NOT NULL')->orderByDesc('a.requested_at')
            ->get(['a.id', 'a.name', 'a.type', 'a.machine_name', 'a.app_version', 'a.requested_at', 'd.id as device_id', 'd.status', 'd.notes',
                'u.full_name as decided_by_name', 'd.approved_at']);

        $result = [];
        foreach ($rows as $r) {
            $status = $r->status === null ? self::PENDING : (string) $r->status;
            $result[] = [
                'id' => (string) $r->id, 'name' => (string) $r->name, 'type' => (string) $r->type,
                'type_text' => self::TYPE_TEXT[(string) $r->type] ?? (string) $r->type,
                'machine_name' => $r->machine_name === null ? null : (string) $r->machine_name,
                'app_version' => $r->app_version === null ? null : (string) $r->app_version,
                'requested_at' => (string) $local((string) $r->requested_at),
                'device_id' => $r->device_id === null ? null : (string) $r->device_id,
                'status' => $status, 'status_text' => self::STATUS_TEXT[$status] ?? $status,
                'notes' => $r->notes === null ? null : (string) $r->notes,
                'decided_by_name' => $r->decided_by_name === null ? null : (string) $r->decided_by_name,
                'decided_at' => $local($r->approved_at === null ? null : (string) $r->approved_at),
            ];
        }

        return $result;
    }

    /** Approve: the devices row ACTIVE (the node issues the credential when the PC checks). */
    public function approve(string $nodeId, string $activationId, ?string $name, WriteContext $context): string
    {
        return $this->decide($nodeId, $activationId, self::ACTIVE, $name, null, $context);
    }

    /** Reject with a note: the devices row REJECTED (the PC sees the note and can ask again). */
    public function reject(string $nodeId, string $activationId, ?string $notes, WriteContext $context): string
    {
        if (trim((string) $notes) === '') {
            throw ValidationException::withMessages(['notes' => 'Catatan wajib diisi untuk menolak.']);
        }

        return $this->decide($nodeId, $activationId, self::REJECTED, null, $notes, $context);
    }

    /** Revoke an active device: refused by its node as soon as the change has been pulled. */
    public function revoke(string $nodeId, string $deviceId, ?string $notes, WriteContext $context): void
    {
        $device = DB::table('devices')->where('id', $deviceId)->where('node_id', $nodeId)->whereNull('deleted_at')->first(['status']);
        abort_if($device === null, 404);
        if ($device->status !== self::ACTIVE) {
            throw ValidationException::withMessages(['device' => 'Hanya perangkat aktif yang bisa dicabut.']);
        }
        $this->writer->update('devices', $deviceId, ['status' => self::REVOKED, 'notes' => $this->note($notes)], $context);
    }

    private function decide(string $nodeId, string $activationId, string $status, ?string $name, ?string $notes, WriteContext $context): string
    {
        return DB::transaction(function () use ($nodeId, $activationId, $status, $name, $notes, $context) {
            $request = DB::table('device_activations')->where('id', $activationId)->where('node_id', $nodeId)->lockForUpdate()
                ->first(['id', 'node_id', 'name', 'type', 'fingerprint']);
            abort_if($request === null, 404);
            if (DB::table('devices')->where('activation_id', $activationId)->exists()) {
                throw ValidationException::withMessages(['device' => 'Permintaan ini sudah diputuskan.']);
            }
            $name = trim((string) $name) === '' ? (string) $request->name : mb_substr(trim((string) $name), 0, 100);

            return $this->writer->create('devices', [
                'node_id' => $nodeId, 'activation_id' => $activationId, 'name' => $name, 'type' => (string) $request->type,
                'fingerprint' => (string) $request->fingerprint, 'public_key' => '', 'status' => $status,
                'approved_by' => $context->userId, 'approved_at' => CarbonImmutable::now('UTC')->format('Y-m-d H:i:s.v'),
                'notes' => $this->note($notes),
            ], $context);
        });
    }

    private function note(?string $notes): ?string
    {
        $notes = trim((string) $notes);

        return $notes === '' ? null : mb_substr($notes, 0, 300);
    }
}
