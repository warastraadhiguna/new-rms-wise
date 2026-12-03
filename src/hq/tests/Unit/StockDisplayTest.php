<?php

use App\Support\Stock\StockDisplay;

/* The HQ stock page shows stock exactly like the cashier: the fixture shared with Pos.Tests (expected from C#). */

it('formats every fixture case like Pos.Shared StockDisplay', function () {
    $json = json_decode((string) file_get_contents(__DIR__.'/../../../../docs/fixtures/stock-display.json'), true, flags: JSON_THROW_ON_ERROR);
    expect($json['cases'])->not->toBeEmpty();
    foreach ($json['cases'] as $case) {
        expect($case['expected'])->not->toBe('')
            ->and(StockDisplay::format($case['base_qty'], $case['unit'], $case['conversion'], $case['base_unit'], $case['base_allows_decimal']))
            ->toBe($case['expected'], json_encode($case));
    }
});
