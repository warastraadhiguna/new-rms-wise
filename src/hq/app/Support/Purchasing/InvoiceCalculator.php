<?php

namespace App\Support\Purchasing;

use App\Support\Decimal;
use Brick\Math\BigDecimal;
use Brick\Math\RoundingMode;
use InvalidArgumentException;

/**
 * Purchase invoice arithmetic (no database): per line qty x price - line discount; the header discount (diskon) and
 * deduction (potongan) are shared over the lines by line total; PPN = tax_pct of what is left, rounded to the currency,
 * shared the same way. Shares are rounded to 4 decimals and the last line takes the remainder, so the lines always add
 * up to the header. base_unit_cost = (line total - its share of discount and deduction [+ its PPN share when $taxInCost,
 * i.e. a business that is not PKP: setting tax.pkp false]) / base qty: the net cost per base
 * unit the average cost will use (a PKP business claims PPN back as input tax, so it is not cost).
 */
final class InvoiceCalculator
{
    /**
     * @param  list<array{qty: string, conversion: string, unit_price: string, discount_amount: string}>  $lines
     * @return array{subtotal: string, discount_amount: string, deduction_amount: string, tax_pct: string, tax_amount: string,
     *     total: string, lines: list<array{qty: string, base_qty: string, unit_price: string, discount_amount: string,
     *     line_total: string, allocated_discount: string, tax_amount: string, base_unit_cost: string}>}
     *
     * @throws InvalidArgumentException with an Indonesian message
     */
    public static function calculate(array $lines, string $discount, string $deduction, string $taxPct, int $currencyDecimals, bool $taxInCost = false): array
    {
        if ($lines === []) {
            throw new InvalidArgumentException('Faktur harus berisi minimal satu baris.');
        }
        $discount = Decimal::of($discount);
        $deduction = Decimal::of($deduction);
        $pct = Decimal::of($taxPct);
        if ($discount->isNegative() || $deduction->isNegative() || $pct->isNegative() || $pct->isGreaterThan(100)) {
            throw new InvalidArgumentException('Diskon, potongan, dan PPN tidak boleh minus (PPN maksimal 100%).');
        }

        $totals = [];
        $subtotal = BigDecimal::zero();
        foreach ($lines as $i => $line) {
            $qty = Decimal::of($line['qty']);
            $price = Decimal::of($line['unit_price']);
            $lineDiscount = Decimal::of($line['discount_amount']);
            if (! $qty->isPositive() || Decimal::of($line['conversion'])->isNegativeOrZero() || $price->isNegative() || $lineDiscount->isNegative()) {
                throw new InvalidArgumentException('Baris '.($i + 1).': qty harus lebih dari 0, harga dan diskon tidak boleh minus.');
            }
            $total = $qty->multipliedBy($price)->minus($lineDiscount)->toScale(Decimal::SCALE, RoundingMode::HalfUp);
            if ($total->isNegative()) {
                throw new InvalidArgumentException('Baris '.($i + 1).': diskon baris lebih besar dari jumlahnya.');
            }
            $totals[] = $total;
            $subtotal = $subtotal->plus($total);
        }
        $cut = $discount->plus($deduction);
        if ($cut->isGreaterThan($subtotal)) {
            throw new InvalidArgumentException('Diskon dan potongan lebih besar dari subtotal.');
        }
        $taxBase = $subtotal->minus($cut);
        $tax = $taxBase->multipliedBy($pct)->dividedBy(100, max(0, $currencyDecimals), RoundingMode::HalfUp)->toScale(Decimal::SCALE);

        $cutShares = self::share($cut, $totals, $subtotal);
        $taxShares = self::share($tax, $totals, $subtotal);
        $result = [];
        foreach ($lines as $i => $line) {
            $baseQty = Decimal::of($line['qty'])->multipliedBy(Decimal::of($line['conversion']));
            $net = $totals[$i]->minus($cutShares[$i])->plus($taxInCost ? $taxShares[$i] : BigDecimal::zero());
            $result[] = [
                'qty' => Decimal::toString($line['qty']),
                'base_qty' => Decimal::toString($baseQty),
                'unit_price' => Decimal::toString($line['unit_price']),
                'discount_amount' => Decimal::toString($line['discount_amount']),
                'line_total' => Decimal::toString($totals[$i]),
                'allocated_discount' => Decimal::toString($cutShares[$i]),
                'tax_amount' => Decimal::toString($taxShares[$i]),
                'base_unit_cost' => Decimal::toString($net->dividedBy($baseQty, Decimal::SCALE, RoundingMode::HalfUp)),
            ];
        }

        return [
            'subtotal' => Decimal::toString($subtotal), 'discount_amount' => Decimal::toString($discount),
            'deduction_amount' => Decimal::toString($deduction), 'tax_pct' => Decimal::toString($pct), 'tax_amount' => Decimal::toString($tax),
            'total' => Decimal::toString($taxBase->plus($tax)), 'lines' => $result,
        ];
    }

    /**
     * $amount split by weight (line totals), 4 decimals, the last line with a weight takes the remainder.
     *
     * @param  list<BigDecimal>  $weights
     * @return list<BigDecimal>
     */
    private static function share(BigDecimal $amount, array $weights, BigDecimal $sum): array
    {
        $shares = array_fill(0, count($weights), BigDecimal::zero());
        if ($amount->isZero() || $sum->isZero()) {
            return $shares;
        }
        $last = 0;
        foreach ($weights as $i => $w) {
            if (! $w->isZero()) {
                $last = $i;
            }
        }
        $given = BigDecimal::zero();
        foreach ($weights as $i => $w) {
            if ($i === $last) {
                $shares[$i] = $amount->minus($given);
                break;
            }
            $shares[$i] = $amount->multipliedBy($w)->dividedBy($sum, Decimal::SCALE, RoundingMode::HalfUp);
            $given = $given->plus($shares[$i]);
        }

        return array_values($shares);
    }
}
