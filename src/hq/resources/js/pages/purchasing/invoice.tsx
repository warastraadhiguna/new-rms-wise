import { Head, Link, router, useForm, usePage } from '@inertiajs/react';
import { Pencil, Tags } from 'lucide-react';
import type { FormEvent } from 'react';
import { useState } from 'react';
import { Field, formatNumber, PageHeader } from '@/components/master-data';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import {
    Dialog,
    DialogContent,
    DialogDescription,
    DialogFooter,
    DialogHeader,
    DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import {
    Table,
    TableBody,
    TableCell,
    TableHead,
    TableHeader,
    TableRow,
} from '@/components/ui/table';
import { InvoiceStatus } from './invoices';

type Invoice = {
    id: number;
    number: string;
    supplier_invoice_no: string | null;
    supplier_id: string;
    supplier_name: string;
    invoice_date: string;
    due_date: string | null;
    subtotal: string;
    discount_amount: string;
    deduction_amount: string;
    tax_pct: string;
    tax_in_cost: number | boolean;
    tax_amount: string;
    total: string;
    paid: string;
    status: string;
    notes: string | null;
    posted_at: string | null;
    posted_by_name: string | null;
    created_by_name: string | null;
    reverses_id: number | null;
    reverses_number: string | null;
    reversed_by_id: number | null;
    reversed_by_number: string | null;
};

type Line = {
    line_no: number;
    sku: string;
    name: string;
    unit_code: string;
    receipt_number: string | null;
    qty_kind: string;
    notes: string | null;
    qty: string;
    base_qty: string;
    unit_price: string;
    discount_amount: string;
    line_total: string;
    allocated_discount: string;
    tax_amount: string;
    base_unit_cost: string;
};

type Props = {
    invoice: Invoice;
    lines: Line[];
    statuses: Record<string, string>;
    canEdit: boolean;
};

const URL = '/pembelian/faktur';

export default function PurchaseInvoiceShow({
    invoice: inv,
    lines,
    statuses,
    canEdit,
}: Props) {
    const { errors } = usePage().props as { errors?: Record<string, string> };
    const [reversing, setReversing] = useState(false);
    const reverse = useForm({ reason: '' });
    const reverseErrors = reverse.errors as Record<string, string>;

    const post = () => {
        if (
            window.confirm(
                `Posting ${inv.number}? Setelah diposting faktur tidak bisa diubah (koreksi dengan faktur balik).`,
            )
        ) {
            router.post(`${URL}/${inv.id}/post`, {}, { preserveScroll: true });
        }
    };
    const submitReverse = (e: FormEvent) => {
        e.preventDefault();
        reverse.post(`${URL}/${inv.id}/reverse`, {
            onSuccess: () => setReversing(false),
        });
    };
    const isPosted =
        inv.status === 'POSTED' &&
        inv.reverses_id === null &&
        inv.reversed_by_id === null;

    return (
        <>
            <Head title={inv.number} />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title={`Faktur ${inv.number}`}
                    description={`${inv.supplier_name}${inv.supplier_invoice_no ? ` · No faktur supplier ${inv.supplier_invoice_no}` : ''}`}
                    actions={
                        <>
                            {inv.status === 'POSTED' && (
                                <Button variant="outline" asChild>
                                    <Link href={`${URL}/${inv.id}/harga`}>
                                        <Tags className="size-4" /> Cek Harga
                                        Jual
                                    </Link>
                                </Button>
                            )}
                            {canEdit && inv.status === 'DRAFT' && (
                                <>
                                    <Button variant="outline" asChild>
                                        <Link href={`${URL}/${inv.id}/edit`}>
                                            <Pencil className="size-4" /> Ubah
                                        </Link>
                                    </Button>
                                    <Button
                                        onClick={post}
                                        data-test="post-invoice"
                                    >
                                        Posting
                                    </Button>
                                    <Button
                                        variant="destructive"
                                        onClick={() =>
                                            window.confirm(
                                                'Batalkan draft ini?',
                                            ) &&
                                            router.post(
                                                `${URL}/${inv.id}/cancel`,
                                            )
                                        }
                                    >
                                        Batalkan Draft
                                    </Button>
                                </>
                            )}
                            {canEdit && isPosted && (
                                <Button
                                    variant="destructive"
                                    onClick={() => setReversing(true)}
                                    data-test="reverse-invoice"
                                >
                                    Buat Faktur Balik
                                </Button>
                            )}
                        </>
                    }
                />
                {(errors?.status || errors?.lines) && (
                    <p
                        className="text-sm text-destructive"
                        data-test="invoice-error"
                    >
                        {errors.status ?? errors.lines}
                    </p>
                )}
                <Card>
                    <CardContent className="grid gap-x-6 gap-y-1 pt-6 text-sm sm:grid-cols-3">
                        <div>
                            Status:{' '}
                            <InvoiceStatus
                                status={inv.status}
                                statuses={statuses}
                                reversal={inv.reverses_id !== null}
                                reversedBy={inv.reversed_by_number}
                            />
                        </div>
                        <div>Tanggal: {inv.invoice_date}</div>
                        <div>Jatuh tempo: {inv.due_date ?? '-'}</div>
                        <div>
                            Dibuat: {inv.created_by_name ?? ''}
                            {inv.posted_at
                                ? ` · Posting ${inv.posted_at} ${inv.posted_by_name ?? ''}`
                                : ''}
                        </div>
                        {inv.reverses_number && (
                            <div>
                                Membalik:{' '}
                                <Link
                                    href={`${URL}/${inv.reverses_id}`}
                                    className="underline"
                                >
                                    {inv.reverses_number}
                                </Link>
                            </div>
                        )}
                        {inv.reversed_by_number && (
                            <div>
                                Dibalik oleh:{' '}
                                <Link
                                    href={`${URL}/${inv.reversed_by_id}`}
                                    className="underline"
                                >
                                    {inv.reversed_by_number}
                                </Link>
                            </div>
                        )}
                        {inv.notes && (
                            <div className="sm:col-span-3">
                                Catatan: {inv.notes}
                            </div>
                        )}
                    </CardContent>
                </Card>
                <Table>
                    <TableHeader>
                        <TableRow>
                            <TableHead className="w-10">No</TableHead>
                            <TableHead>Barang</TableHead>
                            <TableHead>No Terima</TableHead>
                            <TableHead className="text-right">Qty</TableHead>
                            <TableHead>Satuan</TableHead>
                            <TableHead className="text-right">Harga</TableHead>
                            <TableHead className="text-right">Diskon</TableHead>
                            <TableHead className="text-right">Jumlah</TableHead>
                            <TableHead className="text-right">
                                Bagian Diskon/Potongan
                            </TableHead>
                            <TableHead className="text-right">
                                HPP / Satuan Dasar
                            </TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {lines.map((l) => (
                            <TableRow key={l.line_no} data-test="invoice-line">
                                <TableCell>{l.line_no}</TableCell>
                                <TableCell>
                                    <span className="font-mono">{l.sku}</span>{' '}
                                    {l.name}
                                    {l.qty_kind === 'DAMAGED' && (
                                        <div
                                            className="text-xs text-destructive"
                                            data-test="damaged-line"
                                        >
                                            Barang rusak: {l.notes}
                                        </div>
                                    )}
                                </TableCell>
                                <TableCell className="font-mono text-xs">
                                    {l.receipt_number ?? '-'}
                                </TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(l.qty)}
                                </TableCell>
                                <TableCell>{l.unit_code}</TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(l.unit_price)}
                                </TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(l.discount_amount)}
                                </TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(l.line_total)}
                                </TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(l.allocated_discount)}
                                </TableCell>
                                <TableCell
                                    className="text-right"
                                    data-test="base-unit-cost"
                                >
                                    {formatNumber(l.base_unit_cost)}
                                </TableCell>
                            </TableRow>
                        ))}
                    </TableBody>
                </Table>
                <div className="ml-auto grid w-80 grid-cols-2 gap-1 text-sm">
                    <span>Subtotal</span>
                    <span className="text-right">
                        {formatNumber(inv.subtotal)}
                    </span>
                    <span>Diskon</span>
                    <span className="text-right">
                        {formatNumber(inv.discount_amount)}
                    </span>
                    <span>Potongan</span>
                    <span className="text-right">
                        {formatNumber(inv.deduction_amount)}
                    </span>
                    <span>
                        PPN {formatNumber(inv.tax_pct)}%
                        {inv.tax_in_cost ? ' (masuk HPP)' : ''}
                    </span>
                    <span className="text-right">
                        {formatNumber(inv.tax_amount)}
                    </span>
                    <span className="font-semibold">Total</span>
                    <span
                        className="text-right font-semibold"
                        data-test="invoice-total"
                    >
                        {formatNumber(inv.total)}
                    </span>
                    <span>Sudah dibayar</span>
                    <span className="text-right">{formatNumber(inv.paid)}</span>
                </div>
            </div>
            <Dialog open={reversing} onOpenChange={setReversing}>
                <DialogContent>
                    <form onSubmit={submitReverse} className="grid gap-3">
                        <DialogHeader>
                            <DialogTitle>Buat Faktur Balik</DialogTitle>
                            <DialogDescription>
                                Faktur balik menghapus hutang faktur ini; baris
                                penerimaannya bisa difakturkan lagi. Hanya untuk
                                faktur yang belum dibayar.
                            </DialogDescription>
                        </DialogHeader>
                        <Field
                            label="Alasan (wajib)"
                            htmlFor="reason"
                            error={reverseErrors.reason ?? reverseErrors.status}
                        >
                            <Input
                                id="reason"
                                value={reverse.data.reason}
                                onChange={(e) =>
                                    reverse.setData('reason', e.target.value)
                                }
                                maxLength={300}
                            />
                        </Field>
                        <DialogFooter>
                            <Button
                                type="button"
                                variant="outline"
                                onClick={() => setReversing(false)}
                            >
                                Kembali
                            </Button>
                            <Button
                                type="submit"
                                variant="destructive"
                                disabled={reverse.processing}
                            >
                                Buat Faktur Balik
                            </Button>
                        </DialogFooter>
                    </form>
                </DialogContent>
            </Dialog>
        </>
    );
}

PurchaseInvoiceShow.layout = {
    breadcrumbs: [
        { title: 'Pembelian', href: '/pembelian' },
        { title: 'Faktur Pembelian', href: URL },
        { title: 'Detail Faktur', href: URL },
    ],
};
