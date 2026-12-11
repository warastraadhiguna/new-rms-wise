<?php

namespace App\Http\Controllers\MasterData;

use App\Http\Controllers\Controller;
use App\Support\Devices\Devices;
use App\Support\MasterData\WriteContext;
use Illuminate\Http\RedirectResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;
use Inertia\Inertia;
use Inertia\Response;

/** Toko & Gudang → Perangkat (device.manage): approve or reject a PC's activation request, revoke an active device. */
class DeviceController extends Controller
{
    public function index(string $id, Devices $devices): Response
    {
        $node = DB::table('nodes')->where('id', $id)->whereNull('deleted_at')->first(['id', 'code', 'name', 'type']);
        abort_if($node === null, 404);

        return Inertia::render('master-data/devices', ['node' => $node, 'requests' => $devices->forNode($id)]);
    }

    public function approve(Request $request, string $id, string $activation, Devices $devices): RedirectResponse
    {
        $data = $request->validate(['name' => ['nullable', 'string', 'max:100']]);
        $devices->approve($id, $activation, $data['name'] ?? null, WriteContext::fromRequest());

        return $this->saved('Perangkat disetujui. PC itu aktif setelah node sinkron.');
    }

    public function reject(Request $request, string $id, string $activation, Devices $devices): RedirectResponse
    {
        $data = $request->validate(['notes' => ['nullable', 'string', 'max:300']]);
        $devices->reject($id, $activation, $data['notes'] ?? null, WriteContext::fromRequest());

        return $this->saved('Permintaan aktivasi ditolak.');
    }

    public function revoke(Request $request, string $id, string $device, Devices $devices): RedirectResponse
    {
        $data = $request->validate(['notes' => ['nullable', 'string', 'max:300']]);
        $devices->revoke($id, $device, $data['notes'] ?? null, WriteContext::fromRequest());

        return $this->saved('Perangkat dicabut. Node menolaknya setelah sinkron berikutnya.');
    }
}
