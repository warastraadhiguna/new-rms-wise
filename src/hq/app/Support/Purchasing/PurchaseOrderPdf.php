<?php

namespace App\Support\Purchasing;

use App\Support\Decimal;
use App\Support\Printing\ReceiptFormatter;
use App\Support\Settings;
use Carbon\CarbonImmutable;
use Dompdf\Dompdf;
use Dompdf\Options;

/** The printed PO (A4 PDF): letterhead from the receipt settings (receipt.store_name, address, city, phone). */
final class PurchaseOrderPdf
{
    /**
     * @param  array<string, mixed>  $order  PurchaseOrderController::header()
     * @param  list<array<string, mixed>>  $lines  PurchaseOrders::lines()
     */
    public function render(array $order, array $lines): string
    {
        $options = new Options;
        $options->setIsRemoteEnabled(false);
        $options->setDefaultFont('DejaVu Sans');
        $pdf = new Dompdf($options);
        $pdf->loadHtml($this->html($order, $lines), 'UTF-8');
        $pdf->setPaper('A4');
        $pdf->render();

        return (string) $pdf->output();
    }

    /**
     * @param  array<string, mixed>  $order
     * @param  list<array<string, mixed>>  $lines
     */
    public function html(array $order, array $lines): string
    {
        $e = fn (mixed $v): string => htmlspecialchars((string) $v, ENT_QUOTES | ENT_SUBSTITUTE, 'UTF-8');
        $setting = fn (string $key): ?string => is_string($v = Settings::json($key)) ? $v : null;
        $letterhead = ReceiptFormatter::header($setting('receipt.store_name'), $setting('receipt.address'),
            $setting('receipt.city'), $setting('receipt.phone'));
        $date = fn (?string $d): string => $d === null || $d === '' ? '-' : CarbonImmutable::parse($d)->format('d-m-Y');

        $rows = '';
        $total = Decimal::of('0');
        foreach ($lines as $i => $line) {
            $total = $total->plus(Decimal::of((string) $line['amount']));
            $rows .= '<tr><td class="c">'.($i + 1).'</td><td>'.$e($line['sku']).'</td><td>'.$e($line['name']).'</td>'
                .'<td class="r">'.$e(ReceiptFormatter::number((string) $line['qty'])).'</td><td>'.$e($line['unit_code']).'</td>'
                .'<td class="r">'.$e(ReceiptFormatter::number((string) $line['unit_price'])).'</td>'
                .'<td class="r">'.$e(ReceiptFormatter::number((string) $line['amount'])).'</td></tr>';
        }
        $head = $letterhead === [] ? '' : '<div class="kop"><b>'.$e($letterhead[0]).'</b>'
            .implode('', array_map(fn (string $l) => '<br>'.$e($l), array_slice($letterhead, 1))).'</div>';
        $status = $order['status'] === PurchaseOrders::DRAFT ? '<div class="draft">DRAFT</div>' : '';

        return <<<HTML
            <!doctype html><html><head><meta charset="utf-8"><style>
            body { font-family: "DejaVu Sans", sans-serif; font-size: 10pt; }
            .kop { border-bottom: 1px solid #000; padding-bottom: 6px; margin-bottom: 10px; }
            h1 { font-size: 14pt; margin: 0 0 8px; }
            table { width: 100%; border-collapse: collapse; }
            .info td { padding: 1px 4px 1px 0; vertical-align: top; }
            .lines th, .lines td { border: 1px solid #000; padding: 3px 4px; }
            .lines th { background: #eee; }
            .r { text-align: right; } .c { text-align: center; }
            .draft { color: #b00; font-weight: bold; font-size: 12pt; }
            .sign td { padding-top: 50px; text-align: center; width: 50%; }
            </style></head><body>
            {$head}
            <h1>PURCHASE ORDER</h1>{$status}
            <table class="info"><tr>
              <td style="width:50%"><table>
                <tr><td>No. PO</td><td>: {$e($order['number'])}</td></tr>
                <tr><td>Tanggal</td><td>: {$date((string) $order['order_date'])}</td></tr>
                <tr><td>Perkiraan Tiba</td><td>: {$date($order['expected_date'] === null ? null : (string) $order['expected_date'])}</td></tr>
                <tr><td>Kirim ke</td><td>: {$e($order['node_code'])} - {$e($order['node_name'])}</td></tr>
              </table></td>
              <td><table>
                <tr><td>Supplier</td><td>: {$e($order['supplier_name'])}</td></tr>
                <tr><td>Alamat</td><td>: {$e($order['supplier_address'] ?? '-')}</td></tr>
                <tr><td>Telepon</td><td>: {$e($order['supplier_phone'] ?? '-')}</td></tr>
                <tr><td>Salesman</td><td>: {$e($order['sales_rep_name'] ?? '-')}</td></tr>
              </table></td>
            </tr></table>
            <br>
            <table class="lines">
              <tr><th>No</th><th>Kode</th><th>Nama Barang</th><th>Qty</th><th>Satuan</th><th>Harga</th><th>Jumlah</th></tr>
              {$rows}
              <tr><td colspan="6" class="r"><b>Total</b></td><td class="r"><b>{$e(ReceiptFormatter::number((string) $total))}</b></td></tr>
            </table>
            <p>Catatan: {$e($order['notes'] ?? '-')}</p>
            <table class="sign"><tr><td>Hormat kami,<br><br><br><br>( {$e($order['created_by_name'] ?? '')} )</td>
              <td>Supplier,<br><br><br><br>( ............................ )</td></tr></table>
            </body></html>
            HTML;
    }
}
