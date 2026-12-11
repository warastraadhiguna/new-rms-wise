<?php

use Illuminate\Foundation\Inspiring;
use Illuminate\Support\Facades\Artisan;
use Illuminate\Support\Facades\Schedule;

Artisan::command('inspire', function () {
    $this->comment(Inspiring::quote());
})->purpose('Display an inspiring quote');

// HQ stock balances vs the ledger copies, every night (production: `schedule:work` in deploy/hq/systemd/pos-hq-scheduler.service).
Schedule::command('pos:stock-integrity')->dailyAt('02:00')->timezone((string) config('pos.display_timezone'))->withoutOverlapping();
