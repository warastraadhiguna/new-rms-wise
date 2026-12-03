import { Head, router, useForm } from '@inertiajs/react';
import type { FormEvent } from 'react';
import { Field, formatNumber, PageHeader } from '@/components/master-data';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { NativeSelect } from '@/components/ui/native-select';
import {
    Table,
    TableBody,
    TableCell,
    TableHead,
    TableHeader,
    TableRow,
} from '@/components/ui/table';

type OpenLine = {
    key: string;
    kind: 'GOOD' | 'DAMAGED';
    goods_receipt_line_id: string;
    receipt_number: string;
    received_at: string;
    node_code: string;
    po_number: string | null;
    sku: string;
    name: string;
    unit_code: string;
    conversion: string;
    received_qty: string;
    remaining_qty: string;
    unit_price: string;
};

type Line = {
    goods_receipt_line_id: string;
    kind: 'GOOD' | 'DAMAGED';
    notes: string | null;
    qty: string;
    unit_price: string;
    discount_amount: string;
};

type Invoice = {
    id: number;
    number: string;
    supplier_id: string;
    supplier_invoice_no: string | null;
    invoice_date: string;
    due_date: string | null;
    discount_amount: string;
    deduction_amount: string;
    tax_pct: string;
    notes: string | null;
};

type Props = {
    invoice: Invoice | null;
    lines: Line[];
    supplierId: string;
    open: OpenLine[];
    today: string;
    pkp: boolean;
    suppliers: {
        id: string;
        code: string;
        name: string;
        payment_term_days: number | null;
    }[];
};

const URL = '/pembelian/faktur';

const num = (v: string) => {
    const n = Number(v.replace(',', '.'));
    return Number.isFinite(n) ? n : 0;
};
const plain = (v: string | null | undefined) =>
    v === null || v === undefined || v === '' ? '' : String(Number(v));

function addDays(date: string, days: number): string {
    const d = new Date(`${date}T00:00:00`);
    d.setDate(d.getDate() + days);
    return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

/** Picks receipt lines of one supplier that are not invoiced yet; price from the PO, editable. */
export default function PurchaseInvoiceForm({
    invoice,
    lines,
    supplierId,
    open,
    today,
    pkp,
    suppliers,
}: Props) {
    const supplier = suppliers.find((s) => s.id === supplierId);
    const chosen = new Map(
        lines.map((l) => [`${l.goods_receipt_line_id}:${l.kind}`, l]),
    );
    const form = useForm({
        supplier_id: supplierId,
        supplier_invoice_no: invoice?.supplier_invoice_no ?? '',
        invoice_date: invoice?.invoice_date ?? today,
        due_date:
            invoice?.due_date ??
            (supplier?.payment_term_days !== null &&
            supplier?.payment_term_days !== undefined
                ? addDays(today, supplier.payment_term_days)
                : ''),
        discount_amount: plain(invoice?.discount_amount) || '0',
        deduction_amount: plain(invoice?.deduction_amount) || '0',
        tax_pct: plain(invoice?.tax_pct) || '0',
        notes: invoice?.notes ?? '',
        rows: open.map((o) => {
            const line = chosen.get(o.key);
            return {
                goods_receipt_line_id: o.goods_receipt_line_id,
                kind: o.kind,
                notes: line?.notes ?? '',
                // A new invoice takes the good quantities; damaged ones only when ticked on purpose.
                selected: invoice ? line !== undefined : o.kind === 'GOOD',
                qty: line ? plain(line.qty) : plain(o.remaining_qty),
                unit_price: line ? plain(line.unit_price) : plain(o.unit_price),
                discount_amount: line ? plain(line.discount_amount) : '0',
            };
        }),
    });
    const errors = form.errors as Record<string, string>;

    const setRow = (
        index: number,
        patch: Partial<(typeof form.data.rows)[number]>,
    ) =>
        form.setData(
            'rows',
            form.data.rows.map((r, i) =>
                i === index ? { ...r, ...patch } : r,
            ),
        );

    const pickSupplier = (id: string) =>
        router.get(`${URL}/baru`, id === '' ? {} : { supplier_id: id });

    const submit = (e: FormEvent) => {
        e.preventDefault();
        form.transform((d) => ({
            supplier_id: d.supplier_id,
            supplier_invoice_no: d.supplier_invoice_no,
            invoice_date: d.invoice_date,
            due_date: d.due_date,
            discount_amount: d.discount_amount.replace(',', '.'),
            deduction_amount: d.deduction_amount.replace(',', '.'),
            tax_pct: d.tax_pct.replace(',', '.'),
            notes: d.notes,
            lines: d.rows
                .filter((r) => r.selected)
                .map((r) => ({
                    goods_receipt_line_id: r.goods_receipt_line_id,
                    kind: r.kind,
                    notes: r.notes,
                    qty: r.qty.replace(',', '.'),
                    unit_price: r.unit_price.replace(',', '.'),
                    discount_amount: r.discount_amount.replace(',', '.'),
                })),
        }));
        if (invoice) {
            form.put(`${URL}/${invoice.id}`);
        } else {
            form.post(URL);
        }
    };

    const subtotal = form.data.rows
        .filter((r) => r.selected)
        .reduce(
            (s, r) =>
                s + num(r.qty) * num(r.unit_price) - num(r.discount_amount),
            0,
        );
    const base =
        subtotal -
        num(form.data.discount_amount) -
        num(form.data.deduction_amount);
    const tax = Math.round((base * num(form.data.tax_pct)) / 100);

    return (
        <>
            <Head title={invoice ? `Ubah ${invoice.number}` : 'Faktur Baru'} />
            <form onSubmit={submit} className="flex flex-col gap-4 p-4">
                <PageHeader
                    title={
                        invoice
                            ? `Ubah Faktur ${invoice.number}`
                            : 'Faktur Baru'
                    }
                    description={`Disimpan sebagai draft; posting dari halaman faktur. Setelah posted tidak bisa diubah. ${pkp ? 'PKP: PPN tidak masuk HPP.' : 'Bukan PKP: PPN masuk HPP.'}`}
                    actions={
                        <Button
                            type="submit"
                            disabled={form.processing || supplierId === ''}
                            data-test="save-invoice"
                        >
                            Simpan Draft
                        </Button>
                    }
                />
                <Card>
                    <CardContent className="grid gap-3 pt-6 sm:grid-cols-4">
                        <Field
                            label="Supplier"
                            htmlFor="supplier_id"
                            error={errors.supplier_id}
                        >
                            <NativeSelect
                                id="supplier_id"
                                value={supplierId}
                                disabled={invoice !== null}
                                onChange={(e) => pickSupplier(e.target.value)}
                            >
                                <option value="">Pilih supplier</option>
                                {suppliers.map((s) => (
                                    <option key={s.id} value={s.id}>
                                        {s.code} - {s.name}
                                    </option>
                                ))}
                            </NativeSelect>
                        </Field>
                        <Field
                            label="No faktur supplier"
                            htmlFor="supplier_invoice_no"
                            error={errors.supplier_invoice_no}
                        >
                            <Input
                                id="supplier_invoice_no"
                                value={form.data.supplier_invoice_no}
                                onChange={(e) =>
                                    form.setData(
                                        'supplier_invoice_no',
                                        e.target.value,
                                    )
                                }
                                maxLength={60}
                            />
                        </Field>
                        <Field
                            label="Tanggal faktur"
                            htmlFor="invoice_date"
                            error={errors.invoice_date}
                        >
                            <Input
                                id="invoice_date"
                                type="date"
                                value={form.data.invoice_date}
                                onChange={(e) =>
                                    form.setData('invoice_date', e.target.value)
                                }
                            />
                        </Field>
                        <Field
                            label="Jatuh tempo"
                            htmlFor="due_date"
                            error={errors.due_date}
                        >
                            <Input
                                id="due_date"
                                type="date"
                                value={form.data.due_date}
                                onChange={(e) =>
                                    form.setData('due_date', e.target.value)
                                }
                            />
                        </Field>
                        <Field
                            label="Diskon"
                            htmlFor="discount_amount"
                            error={errors.discount_amount}
                        >
                            <Input
                                id="discount_amount"
                                inputMode="decimal"
                                value={form.data.discount_amount}
                                onChange={(e) =>
                                    form.setData(
                                        'discount_amount',
                                        e.target.value,
                                    )
                                }
                            />
                        </Field>
                        <Field
                            label="Potongan"
                            htmlFor="deduction_amount"
                            error={errors.deduction_amount}
                        >
                            <Input
                                id="deduction_amount"
                                inputMode="decimal"
                                value={form.data.deduction_amount}
                                onChange={(e) =>
                                    form.setData(
                                        'deduction_amount',
                                        e.target.value,
                                    )
                                }
                            />
                        </Field>
                        <Field
                            label="PPN (%)"
                            htmlFor="tax_pct"
                            error={errors.tax_pct}
                        >
                            <Input
                                id="tax_pct"
                                inputMode="decimal"
                                value={form.data.tax_pct}
                                onChange={(e) =>
                                    form.setData('tax_pct', e.target.value)
                                }
                            />
                        </Field>
                        <Field
                            label="Catatan"
                            htmlFor="notes"
                            error={errors.notes}
                        >
                            <Input
                                id="notes"
                                value={form.data.notes}
                                onChange={(e) =>
                                    form.setData('notes', e.target.value)
                                }
                            />
                        </Field>
                    </CardContent>
                </Card>
                <Card>
                    <CardHeader>
                        <CardTitle>Penerimaan yang belum difakturkan</CardTitle>
                    </CardHeader>
                    <CardContent className="grid gap-2">
                        {errors.lines && (
                            <p className="text-sm text-destructive">
                                {errors.lines}
                            </p>
                        )}
                        <Table>
                            <TableHeader>
                                <TableRow>
                                    <TableHead className="w-8" />
                                    <TableHead>No Terima</TableHead>
                                    <TableHead>PO</TableHead>
                                    <TableHead>Barang</TableHead>
                                    <TableHead>Satuan</TableHead>
                                    <TableHead className="text-right">
                                        Belum Difakturkan
                                    </TableHead>
                                    <TableHead className="w-28 text-right">
                                        Qty
                                    </TableHead>
                                    <TableHead className="w-36 text-right">
                                        Harga
                                    </TableHead>
                                    <TableHead className="w-28 text-right">
                                        Diskon Baris
                                    </TableHead>
                                    <TableHead className="text-right">
                                        Jumlah
                                    </TableHead>
                                </TableRow>
                            </TableHeader>
                            <TableBody>
                                {open.map((o, i) => {
                                    const r = form.data.rows[i];
                                    return (
                                        <TableRow
                                            key={o.key}
                                            data-test="open-line"
                                        >
                                            <TableCell>
                                                <input
                                                    type="checkbox"
                                                    checked={r.selected}
                                                    onChange={(e) =>
                                                        setRow(i, {
                                                            selected:
                                                                e.target
                                                                    .checked,
                                                        })
                                                    }
                                                    aria-label={`Pilih ${o.name}`}
                                                />
                                            </TableCell>
                                            <TableCell className="font-mono text-xs">
                                                {o.receipt_number}
                                                <div className="text-muted-foreground">
                                                    {o.node_code} ·{' '}
                                                    {o.received_at}
                                                </div>
                                            </TableCell>
                                            <TableCell className="font-mono text-xs">
                                                {o.po_number ?? '-'}
                                            </TableCell>
                                            <TableCell>
                                                <span className="font-mono">
                                                    {o.sku}
                                                </span>{' '}
                                                {o.name}
                                                {o.kind === 'DAMAGED' && (
                                                    <div className="grid gap-1">
                                                        <span className="text-xs font-semibold text-destructive">
                                                            Qty RUSAK —
                                                            difakturkan hanya
                                                            bila dicentang
                                                        </span>
                                                        {r.selected && (
                                                            <Input
                                                                value={r.notes}
                                                                onChange={(e) =>
                                                                    setRow(i, {
                                                                        notes: e
                                                                            .target
                                                                            .value,
                                                                    })
                                                                }
                                                                placeholder="Keterangan (wajib)"
                                                                maxLength={300}
                                                                aria-label="Keterangan rusak"
                                                            />
                                                        )}
                                                    </div>
                                                )}
                                            </TableCell>
                                            <TableCell>{o.unit_code}</TableCell>
                                            <TableCell className="text-right">
                                                {formatNumber(o.remaining_qty)}
                                            </TableCell>
                                            <TableCell>
                                                <Input
                                                    className="text-right"
                                                    value={r.qty}
                                                    disabled={!r.selected}
                                                    onChange={(e) =>
                                                        setRow(i, {
                                                            qty: e.target.value,
                                                        })
                                                    }
                                                    aria-label="Qty"
                                                />
                                            </TableCell>
                                            <TableCell>
                                                <Input
                                                    className="text-right"
                                                    value={r.unit_price}
                                                    disabled={!r.selected}
                                                    onChange={(e) =>
                                                        setRow(i, {
                                                            unit_price:
                                                                e.target.value,
                                                        })
                                                    }
                                                    aria-label="Harga"
                                                />
                                            </TableCell>
                                            <TableCell>
                                                <Input
                                                    className="text-right"
                                                    value={r.discount_amount}
                                                    disabled={!r.selected}
                                                    onChange={(e) =>
                                                        setRow(i, {
                                                            discount_amount:
                                                                e.target.value,
                                                        })
                                                    }
                                                    aria-label="Diskon baris"
                                                />
                                            </TableCell>
                                            <TableCell className="text-right">
                                                {r.selected
                                                    ? formatNumber(
                                                          num(r.qty) *
                                                              num(
                                                                  r.unit_price,
                                                              ) -
                                                              num(
                                                                  r.discount_amount,
                                                              ),
                                                      )
                                                    : ''}
                                            </TableCell>
                                        </TableRow>
                                    );
                                })}
                                {open.length === 0 && (
                                    <TableRow>
                                        <TableCell
                                            colSpan={10}
                                            className="py-6 text-center text-muted-foreground"
                                        >
                                            {supplierId === ''
                                                ? 'Pilih supplier dulu.'
                                                : 'Tidak ada penerimaan supplier ini yang belum difakturkan.'}
                                        </TableCell>
                                    </TableRow>
                                )}
                            </TableBody>
                        </Table>
                        <div className="ml-auto grid w-72 grid-cols-2 gap-1 text-sm">
                            <span>Subtotal</span>
                            <span className="text-right">
                                {formatNumber(subtotal)}
                            </span>
                            <span>Diskon + potongan</span>
                            <span className="text-right">
                                {formatNumber(
                                    num(form.data.discount_amount) +
                                        num(form.data.deduction_amount),
                                )}
                            </span>
                            <span>PPN</span>
                            <span className="text-right">
                                {formatNumber(tax)}
                            </span>
                            <span className="font-semibold">Total</span>
                            <span className="text-right font-semibold">
                                {formatNumber(base + tax)}
                            </span>
                        </div>
                    </CardContent>
                </Card>
            </form>
        </>
    );
}

PurchaseInvoiceForm.layout = {
    breadcrumbs: [
        { title: 'Pembelian', href: '/pembelian' },
        { title: 'Faktur Pembelian', href: URL },
        { title: 'Form Faktur', href: URL },
    ],
};
