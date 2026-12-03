<?php

use App\Support\Purchasing\InvoiceCalculator;

/* Purchase invoice arithmetic: line totals, shared discount/deduction and PPN, base_unit_cost per base unit. */

function line(string $qty, string $conversion, string $price, string $discount = '0'): array
{
    return ['qty' => $qty, 'conversion' => $conversion, 'unit_price' => $price, 'discount_amount' => $discount];
}

it('computes totals without discounts or tax', function () {
    $r = InvoiceCalculator::calculate([line('10', '12', '24000'), line('5', '1', '1500')], '0', '0', '0', 0);

    expect($r['subtotal'])->toBe('247500.0000')
        ->and($r['total'])->toBe('247500.0000')
        ->and($r['lines'][0]['base_qty'])->toBe('120.0000')
        ->and($r['lines'][0]['base_unit_cost'])->toBe('2000.0000')        // 24000 per box of 12
        ->and($r['lines'][1]['base_unit_cost'])->toBe('1500.0000');
});

it('shares discount and deduction by line total and leaves PPN out of the cost', function () {
    // 100000 + 50000 = 150000; diskon 10000 + potongan 5000 = 15000 → 10000 / 5000; PPN 11% of 135000 = 14850
    $r = InvoiceCalculator::calculate([line('10', '1', '10000'), line('2', '5', '25000')], '10000', '5000', '11', 0);

    expect($r['tax_amount'])->toBe('14850.0000')
        ->and($r['total'])->toBe('149850.0000')
        ->and($r['lines'][0]['allocated_discount'])->toBe('10000.0000')
        ->and($r['lines'][1]['allocated_discount'])->toBe('5000.0000')
        ->and($r['lines'][0]['tax_amount'])->toBe('9900.0000')
        ->and($r['lines'][1]['tax_amount'])->toBe('4950.0000')
        ->and($r['lines'][0]['base_unit_cost'])->toBe('9000.0000')        // (100000 - 10000) / 10
        ->and($r['lines'][1]['base_unit_cost'])->toBe('4500.0000');       // (50000 - 5000) / 10 base units
});

it('applies the line discount before sharing and rounds PPN to the currency', function () {
    $r = InvoiceCalculator::calculate([line('3', '1', '3333', '99')], '0', '0', '11', 0);

    expect($r['lines'][0]['line_total'])->toBe('9900.0000')
        ->and($r['tax_amount'])->toBe('1089.0000')
        ->and($r['lines'][0]['base_unit_cost'])->toBe('3300.0000');

    $odd = InvoiceCalculator::calculate([line('1', '1', '1001')], '0', '0', '11', 0);
    expect($odd['tax_amount'])->toBe('110.0000');                          // 110.11 → 110
    expect(InvoiceCalculator::calculate([line('1', '1', '1001')], '0', '0', '11', 2)['tax_amount'])->toBe('110.1100');
});

it('makes the shares add up exactly when they do not divide evenly', function () {
    $r = InvoiceCalculator::calculate([line('1', '1', '1000'), line('1', '1', '1000'), line('1', '1', '1000')], '100', '0', '0', 0);
    $shares = array_map(fn ($l) => $l['allocated_discount'], $r['lines']);

    expect($shares)->toBe(['33.3333', '33.3333', '33.3334'])
        ->and(array_sum(array_map('floatval', $shares)))->toEqualWithDelta(100.0, 0.00001);
});

it('keeps a free line out of the shares', function () {
    $r = InvoiceCalculator::calculate([line('1', '1', '1000'), line('2', '1', '0')], '100', '0', '0', 0);
    expect($r['lines'][0]['allocated_discount'])->toBe('100.0000')
        ->and($r['lines'][1]['allocated_discount'])->toBe('0.0000')
        ->and($r['lines'][1]['base_unit_cost'])->toBe('0.0000');
});

it('refuses bad input with Indonesian messages', function (array $lines, string $discount, string $taxPct, string $message) {
    expect(fn () => InvoiceCalculator::calculate($lines, $discount, '0', $taxPct, 0))->toThrow(InvalidArgumentException::class, $message);
})->with([
    [[], '0', '0', 'minimal satu baris'],
    [[line('0', '1', '100')], '0', '0', 'qty harus lebih dari 0'],
    [[line('1', '1', '100', '150')], '0', '0', 'diskon baris lebih besar'],
    [[line('1', '1', '100')], '101', '0', 'lebih besar dari subtotal'],
    [[line('1', '1', '100')], '0', '101', 'PPN maksimal 100%'],
]);

it('puts the PPN share into base_unit_cost when the business is not PKP', function () {
    $lines = [line('10', '1', '10000'), line('2', '5', '25000')];
    $pkp = InvoiceCalculator::calculate($lines, '10000', '5000', '11', 0, taxInCost: false);
    $notPkp = InvoiceCalculator::calculate($lines, '10000', '5000', '11', 0, taxInCost: true);

    expect($notPkp['total'])->toBe($pkp['total'])                         // the invoice itself is the same
        ->and($pkp['lines'][0]['base_unit_cost'])->toBe('9000.0000')
        ->and($notPkp['lines'][0]['base_unit_cost'])->toBe('9990.0000')   // (100000 - 10000 + 9900) / 10
        ->and($notPkp['lines'][1]['base_unit_cost'])->toBe('4995.0000');  // (50000 - 5000 + 4950) / 10
});
