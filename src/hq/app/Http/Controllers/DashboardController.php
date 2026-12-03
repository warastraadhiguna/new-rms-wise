<?php

namespace App\Http\Controllers;

use App\Support\Monitoring\NodeMonitor;
use App\Support\Stock\StockIntegrity;
use App\Sync\SyncRejections;
use Carbon\CarbonImmutable;
use Inertia\Inertia;
use Inertia\Response;

/**
 * Dashboard: every node's sync state (green / yellow / red), today's sales per store as far as they reached HQ,
 * the documents HQ refused for good (still open), and the last stock integrity check.
 */
class DashboardController extends Controller
{
    public function __invoke(NodeMonitor $monitor, SyncRejections $rejections, StockIntegrity $integrity): Response
    {
        $now = CarbonImmutable::now('UTC');

        return Inertia::render('dashboard', [
            'nodes' => $monitor->nodes($now),
            'salesToday' => $monitor->salesToday($now),
            'openRejections' => $rejections->openCount(),
            'integrity' => $integrity->latest(),
            'checkedAt' => $now->setTimezone((string) config('pos.display_timezone'))->format('H:i'),
        ]);
    }
}
