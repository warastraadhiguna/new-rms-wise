import { Head, Link, router, useForm } from '@inertiajs/react';
import type { FormEvent } from 'react';
import { useState } from 'react';
import { Field, formatNumber, PageHeader } from '@/components/master-data';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import {
    Dialog,
    DialogContent,
    DialogDescription,
    DialogFooter,
    DialogHeader,
    DialogTitle,
} from '@/components/ui/dialog';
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
import type { DueState } from './payables';
import { DUE_CLASS } from './payables';

type Invoice = {
    id: number;
    number: string;
    supplier_invoice_no: string | null;
    invoice_date: string;
    due_date: string | null;
    total: string;
    paid: string;
    outstanding: string;
    due_state: DueState;
};

type Payment = {
    id: number;
    number: string;
    paid_date: string;
    method: string;
    amount: string;
    reference: string | null;
    notes: string | null;
    created_by_name: string | null;
    reverses_number: string | null;
    voided_by_number: string | null;
    allocations: {
        invoice_id: number;
        invoice_number: string;
        amount: string;
    }[];
};

type Props = {
    supplier: {
        id: string;
        code: string;
        name: string;
        payment_term_days: number | null;
        bank_account: string | null;
    };
    all: boolean;
    invoices: Invoice[];
    history: Payment[];
    methods: { id: string; code: string; name: string }[];
    today: string;
    canPay: boolean;
    canVoid: boolean;
};

const URL = '/pembelian/hutang';

const DUE_LABEL: Record<DueState, string> = {
    OVERDUE: 'Lewat tempo',
    DUE_SOON: '≤ 7 hari',
    OPEN: '',
    PAID: 'Lunas',
};

/** One supplier: open invoices (overdue red), one payment over several invoices, and the instalment history. */
export default function Payable({
    supplier,
    all,
    invoices,
    history,
    methods,
    today,
    canPay,
    canVoid,
}: Props) {
    const [voiding, setVoiding] = useState<Payment | null>(null);
    const voidForm = useForm({ reason: '' });
    const voidErrors = voidForm.errors as Record<string, string>;
    const submitVoid = (e: FormEvent) => {
        e.preventDefault();
        if (voiding) {
            voidForm.post(`${URL}/${supplier.id}/bayar/${voiding.id}/void`, {
                preserveScroll: true,
                onSuccess: () => setVoiding(null),
            });
        }
    };
    const form = useForm({
        paid_date: today,
        payment_method_id:
            methods.find((m) => m.code === 'TRANSFER')?.id ??
            methods[0]?.id ??
            '',
        reference: '',
        notes: '',
        allocations: Object.fromEntries(
            invoices.map((i) => [String(i.id), '']),
        ) as Record<string, string>,
    });
    const errors = form.errors as Record<string, string>;
    const sum = Object.values(form.data.allocations).reduce(
        (s, v) => s + (Number(v.replace(',', '.')) || 0),
        0,
    );
    const outstanding = invoices.reduce((s, i) => s + Number(i.outstanding), 0);

    const submit = (e: FormEvent) => {
        e.preventDefault();
        form.transform((d) => ({
            ...d,
            allocations: Object.fromEntries(
                Object.entries(d.allocations)
                    .filter(([, v]) => v.trim() !== '')
                    .map(([k, v]) => [k, v.replace(',', '.')]),
            ),
        }));
        form.post(`${URL}/${supplier.id}/bayar`, {
            preserveScroll: true,
            onSuccess: () => form.reset('allocations', 'reference', 'notes'),
        });
    };

    const setAmount = (id: number, value: string) =>
        form.setData('allocations', {
            ...form.data.allocations,
            [String(id)]: value,
        });

    return (
        <>
            <Head title={`Hutang ${supplier.name}`} />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title={`Hutang ${supplier.code} - ${supplier.name}`}
                    description={`Termin ${supplier.payment_term_days ?? '-'} hari${supplier.bank_account ? ` · Rekening: ${supplier.bank_account}` : ''} · Sisa hutang Rp ${formatNumber(outstanding)}`}
                    actions={
                        <Button
                            variant="outline"
                            onClick={() =>
                                router.get(
                                    `${URL}/${supplier.id}`,
                                    all ? {} : { all: 1 },
                                )
                            }
                        >
                            {all
                                ? 'Hanya yang belum lunas'
                                : 'Tampilkan semua faktur'}
                        </Button>
                    }
                />
                <form onSubmit={submit} className="grid gap-4">
                    {errors.allocations && (
                        <p className="text-sm text-destructive">
                            {errors.allocations}
                        </p>
                    )}
                    <Table>
                        <TableHeader>
                            <TableRow>
                                <TableHead>No Faktur</TableHead>
                                <TableHead>No Faktur Supplier</TableHead>
                                <TableHead>Tanggal</TableHead>
                                <TableHead>Jatuh Tempo</TableHead>
                                <TableHead className="text-right">
                                    Total
                                </TableHead>
                                <TableHead className="text-right">
                                    Sudah Dibayar
                                </TableHead>
                                <TableHead className="text-right">
                                    Sisa
                                </TableHead>
                                {canPay && (
                                    <TableHead className="w-40 text-right">
                                        Bayar
                                    </TableHead>
                                )}
                            </TableRow>
                        </TableHeader>
                        <TableBody>
                            {invoices.map((i) => (
                                <TableRow
                                    key={i.id}
                                    data-test="payable-invoice"
                                >
                                    <TableCell className="font-mono">
                                        <Link
                                            href={`/pembelian/faktur/${i.id}`}
                                            className="underline-offset-2 hover:underline"
                                        >
                                            {i.number}
                                        </Link>
                                    </TableCell>
                                    <TableCell>
                                        {i.supplier_invoice_no ?? '-'}
                                    </TableCell>
                                    <TableCell>{i.invoice_date}</TableCell>
                                    <TableCell
                                        className={DUE_CLASS[i.due_state]}
                                        data-test="due-state"
                                    >
                                        {i.due_date ?? '-'}{' '}
                                        {DUE_LABEL[i.due_state] &&
                                            `(${DUE_LABEL[i.due_state]})`}
                                    </TableCell>
                                    <TableCell className="text-right">
                                        {formatNumber(i.total)}
                                    </TableCell>
                                    <TableCell className="text-right">
                                        {formatNumber(i.paid)}
                                    </TableCell>
                                    <TableCell className="text-right font-medium">
                                        {formatNumber(i.outstanding)}
                                    </TableCell>
                                    {canPay && (
                                        <TableCell>
                                            {i.due_state !== 'PAID' && (
                                                <div className="flex gap-1">
                                                    <Input
                                                        className="text-right"
                                                        value={
                                                            form.data
                                                                .allocations[
                                                                String(i.id)
                                                            ] ?? ''
                                                        }
                                                        onChange={(e) =>
                                                            setAmount(
                                                                i.id,
                                                                e.target.value,
                                                            )
                                                        }
                                                        aria-label={`Bayar ${i.number}`}
                                                    />
                                                    <Button
                                                        type="button"
                                                        variant="ghost"
                                                        size="sm"
                                                        onClick={() =>
                                                            setAmount(
                                                                i.id,
                                                                String(
                                                                    Number(
                                                                        i.outstanding,
                                                                    ),
                                                                ),
                                                            )
                                                        }
                                                        title="Bayar lunas"
                                                    >
                                                        Lunas
                                                    </Button>
                                                </div>
                                            )}
                                            {errors[`allocations.${i.id}`] && (
                                                <p className="text-xs text-destructive">
                                                    {
                                                        errors[
                                                            `allocations.${i.id}`
                                                        ]
                                                    }
                                                </p>
                                            )}
                                        </TableCell>
                                    )}
                                </TableRow>
                            ))}
                            {invoices.length === 0 && (
                                <TableRow>
                                    <TableCell
                                        colSpan={8}
                                        className="py-6 text-center text-muted-foreground"
                                    >
                                        Tidak ada hutang terbuka.
                                    </TableCell>
                                </TableRow>
                            )}
                        </TableBody>
                    </Table>
                    {canPay && invoices.some((i) => i.due_state !== 'PAID') && (
                        <Card>
                            <CardHeader>
                                <CardTitle>Pembayaran hutang</CardTitle>
                            </CardHeader>
                            <CardContent className="grid gap-3 sm:grid-cols-5">
                                <Field
                                    label="Tanggal bayar"
                                    htmlFor="paid_date"
                                    error={errors.paid_date}
                                >
                                    <Input
                                        id="paid_date"
                                        type="date"
                                        value={form.data.paid_date}
                                        onChange={(e) =>
                                            form.setData(
                                                'paid_date',
                                                e.target.value,
                                            )
                                        }
                                    />
                                </Field>
                                <Field
                                    label="Cara bayar"
                                    htmlFor="payment_method_id"
                                    error={errors.payment_method_id}
                                >
                                    <NativeSelect
                                        id="payment_method_id"
                                        value={form.data.payment_method_id}
                                        onChange={(e) =>
                                            form.setData(
                                                'payment_method_id',
                                                e.target.value,
                                            )
                                        }
                                    >
                                        {methods.map((m) => (
                                            <option key={m.id} value={m.id}>
                                                {m.name}
                                            </option>
                                        ))}
                                    </NativeSelect>
                                </Field>
                                <Field
                                    label="Referensi (no transfer/cek)"
                                    htmlFor="reference"
                                    error={errors.reference}
                                >
                                    <Input
                                        id="reference"
                                        value={form.data.reference}
                                        onChange={(e) =>
                                            form.setData(
                                                'reference',
                                                e.target.value,
                                            )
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
                                            form.setData(
                                                'notes',
                                                e.target.value,
                                            )
                                        }
                                    />
                                </Field>
                                <div className="flex items-end justify-between gap-2">
                                    <span className="text-sm">
                                        Total bayar{' '}
                                        <b data-test="payment-sum">
                                            {formatNumber(sum)}
                                        </b>
                                    </span>
                                    <Button
                                        type="submit"
                                        disabled={sum <= 0 || form.processing}
                                        data-test="pay"
                                    >
                                        Simpan
                                    </Button>
                                </div>
                            </CardContent>
                        </Card>
                    )}
                </form>
                <Card>
                    <CardHeader>
                        <CardTitle>Riwayat angsuran hutang</CardTitle>
                    </CardHeader>
                    <CardContent>
                        {history.length === 0 ? (
                            <p className="text-sm text-muted-foreground">
                                Belum ada pembayaran.
                            </p>
                        ) : (
                            <Table>
                                <TableHeader>
                                    <TableRow>
                                        <TableHead>No Bayar</TableHead>
                                        <TableHead>Tanggal</TableHead>
                                        <TableHead>Cara Bayar</TableHead>
                                        <TableHead>Referensi</TableHead>
                                        <TableHead>Untuk Faktur</TableHead>
                                        <TableHead className="text-right">
                                            Jumlah
                                        </TableHead>
                                        <TableHead>Oleh</TableHead>
                                        <TableHead />
                                    </TableRow>
                                </TableHeader>
                                <TableBody>
                                    {history.map((p) => (
                                        <TableRow
                                            key={p.id}
                                            data-test="payment-row"
                                        >
                                            <TableCell className="font-mono">
                                                {p.number}
                                            </TableCell>
                                            <TableCell>{p.paid_date}</TableCell>
                                            <TableCell>{p.method}</TableCell>
                                            <TableCell>
                                                {p.reference ?? '-'}
                                            </TableCell>
                                            <TableCell className="text-xs">
                                                {p.allocations.map((a) => (
                                                    <div key={a.invoice_id}>
                                                        {a.invoice_number}:{' '}
                                                        {formatNumber(a.amount)}
                                                    </div>
                                                ))}
                                            </TableCell>
                                            <TableCell className="text-right">
                                                {formatNumber(p.amount)}
                                            </TableCell>
                                            <TableCell>
                                                {p.created_by_name ?? ''}
                                            </TableCell>
                                            <TableCell>
                                                {p.reverses_number ? (
                                                    <span className="text-xs text-muted-foreground">
                                                        Batal{' '}
                                                        {p.reverses_number}
                                                    </span>
                                                ) : p.voided_by_number ? (
                                                    <span className="text-xs text-destructive">
                                                        Dibatalkan (
                                                        {p.voided_by_number})
                                                    </span>
                                                ) : (
                                                    canVoid && (
                                                        <Button
                                                            size="sm"
                                                            variant="outline"
                                                            onClick={() => {
                                                                voidForm.reset();
                                                                setVoiding(p);
                                                            }}
                                                            data-test="void-payment"
                                                        >
                                                            Batalkan
                                                        </Button>
                                                    )
                                                )}
                                            </TableCell>
                                        </TableRow>
                                    ))}
                                </TableBody>
                            </Table>
                        )}
                    </CardContent>
                </Card>
            </div>
            <Dialog
                open={voiding !== null}
                onOpenChange={(o) => !o && setVoiding(null)}
            >
                <DialogContent>
                    <form onSubmit={submitVoid} className="grid gap-3">
                        <DialogHeader>
                            <DialogTitle>
                                Batalkan pembayaran {voiding?.number}
                            </DialogTitle>
                            <DialogDescription>
                                Dibuat dokumen balik; hutang faktur yang dibayar
                                terbuka lagi. Pembayaran tidak dihapus.
                            </DialogDescription>
                        </DialogHeader>
                        <Field
                            label="Alasan (wajib)"
                            htmlFor="void-reason"
                            error={voidErrors.reason ?? voidErrors.void}
                        >
                            <Input
                                id="void-reason"
                                value={voidForm.data.reason}
                                onChange={(e) =>
                                    voidForm.setData('reason', e.target.value)
                                }
                                maxLength={300}
                            />
                        </Field>
                        <DialogFooter>
                            <Button
                                type="button"
                                variant="outline"
                                onClick={() => setVoiding(null)}
                            >
                                Kembali
                            </Button>
                            <Button
                                type="submit"
                                variant="destructive"
                                disabled={voidForm.processing}
                            >
                                Batalkan Pembayaran
                            </Button>
                        </DialogFooter>
                    </form>
                </DialogContent>
            </Dialog>
        </>
    );
}

Payable.layout = {
    breadcrumbs: [
        { title: 'Pembelian', href: '/pembelian' },
        { title: 'Hutang', href: URL },
        { title: 'Hutang Supplier', href: URL },
    ],
};
