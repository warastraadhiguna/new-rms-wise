import { Head, router, useForm } from '@inertiajs/react';
import type { FormEvent } from 'react';
import { Field, formatNumber, PageHeader } from '@/components/master-data';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import {
    Table,
    TableBody,
    TableCell,
    TableHead,
    TableHeader,
    TableRow,
} from '@/components/ui/table';
import { CountState } from './counts';

type Line = {
    sku: string;
    name: string;
    base_unit: string;
    expiry_date: string | null;
    system_qty: string;
    counted_qty: string;
    diff_qty: string;
    unit_cost: string | null;
    diff_value: string | null;
    is_zeroed: boolean;
    counted_at: string;
    counted_by_name: string | null;
};

type Count = {
    id: string;
    number: string;
    kind: string;
    scope: string;
    notes: string | null;
    started_at: string | null;
    submitted_at: string | null;
    node_code: string;
    node_name: string;
    location_code: string;
    submitted_by_name: string | null;
    state: string;
    decision_notes: string | null;
    decided_at: string | null;
    decided_by_name: string | null;
};

type Props = {
    count: Count;
    lines: Line[];
    total_value: string;
    unpriced: number;
    cost_source: 'LAST_INVOICE' | 'OPENING';
    onlyDiff: boolean;
    states: Record<string, string>;
    canDecide: boolean;
};

const URL = '/stok/opname';

export default function StockCount({
    count: c,
    lines,
    total_value,
    unpriced,
    cost_source,
    onlyDiff,
    states,
    canDecide,
}: Props) {
    const form = useForm({ decision: '', notes: '' });
    const opening = c.kind === 'OPENING';
    const costLabel =
        cost_source === 'OPENING'
            ? 'harga pokok awal dari RMS 2'
            : 'harga beli faktur terakhir';
    const errors = form.errors as Record<string, string>;

    const decide = (decision: 'APPROVED' | 'REJECTED') => (e?: FormEvent) => {
        e?.preventDefault();
        const question =
            decision === 'APPROVED'
                ? opening
                    ? `Setujui ${c.number}? Hasil hitung menjadi saldo awal stok lokasi ${c.location_code}.`
                    : `Setujui ${c.number}? Node akan menyesuaikan stok sebesar selisihnya.`
                : `Tolak ${c.number}?`;
        if (!window.confirm(question)) {
            return;
        }
        form.transform((d) => ({ ...d, decision }));
        form.post(`${URL}/${c.id}/decide`, { preserveScroll: true });
    };

    return (
        <>
            <Head title={c.number} />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title={`${opening ? 'Stok Awal' : 'Stok Opname'} ${c.number}`}
                    description={`${c.node_code} - ${c.node_name} · Lokasi ${c.location_code} · ${opening ? 'Stok Awal (saldo awal, cakupan penuh)' : c.scope === 'FULL' ? 'Penuh' : 'Sebagian'} · diajukan ${c.submitted_at ?? '-'} ${c.submitted_by_name ?? ''}`}
                />
                <Card>
                    <CardContent className="grid gap-1 pt-6 text-sm">
                        <div>
                            Status:{' '}
                            <CountState state={c.state} states={states} />
                            {c.decided_at &&
                                ` · ${c.decided_at} ${c.decided_by_name ?? ''}`}
                            {c.decision_notes && ` — ${c.decision_notes}`}
                        </div>
                        {c.notes && <div>Keterangan: {c.notes}</div>}
                        <div data-test="total-value">
                            {opening
                                ? 'Perkiraan nilai stok awal'
                                : 'Perkiraan nilai selisih'}
                            : <b>Rp {formatNumber(total_value)}</b>{' '}
                            <span className="text-muted-foreground">
                                ({costLabel}, belum HPP rata-rata
                                {unpriced > 0
                                    ? `; ${unpriced} baris tanpa harga`
                                    : ''}
                                )
                            </span>
                        </div>
                    </CardContent>
                </Card>
                <label className="flex items-center gap-2 text-sm">
                    <input
                        type="checkbox"
                        checked={onlyDiff}
                        onChange={(e) =>
                            router.get(
                                `${URL}/${c.id}`,
                                e.target.checked ? { selisih: 1 } : {},
                                { preserveScroll: true, replace: true },
                            )
                        }
                        data-test="only-diff"
                    />
                    Hanya yang selisih
                </label>
                <Table>
                    <TableHeader>
                        <TableRow>
                            <TableHead>Barang</TableHead>
                            <TableHead>Expired</TableHead>
                            <TableHead className="text-right">
                                Stok Sistem (saat dihitung)
                            </TableHead>
                            <TableHead className="text-right">
                                Hasil Hitung
                            </TableHead>
                            <TableHead className="text-right">
                                Selisih
                            </TableHead>
                            <TableHead className="text-right">
                                {cost_source === 'OPENING'
                                    ? 'Harga Pokok Awal (RMS 2)'
                                    : 'Harga Beli Faktur Terakhir'}
                            </TableHead>
                            <TableHead className="text-right">
                                Nilai Selisih
                            </TableHead>
                            <TableHead>Dihitung</TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {lines.map((l, i) => {
                            const diff = Number(l.diff_qty);
                            return (
                                <TableRow key={i} data-test="count-line">
                                    <TableCell>
                                        <span className="font-mono">
                                            {l.sku}
                                        </span>{' '}
                                        {l.name}
                                        {l.is_zeroed && (
                                            <span className="text-xs text-muted-foreground">
                                                {' '}
                                                (anggap 0)
                                            </span>
                                        )}
                                    </TableCell>
                                    <TableCell>
                                        {l.expiry_date ?? '-'}
                                    </TableCell>
                                    <TableCell className="text-right">
                                        {formatNumber(l.system_qty)}{' '}
                                        {l.base_unit}
                                    </TableCell>
                                    <TableCell className="text-right">
                                        {formatNumber(l.counted_qty)}
                                    </TableCell>
                                    <TableCell
                                        className={`text-right font-medium ${diff < 0 ? 'text-destructive' : diff > 0 ? 'text-green-700 dark:text-green-400' : ''}`}
                                    >
                                        {formatNumber(l.diff_qty)}
                                    </TableCell>
                                    <TableCell className="text-right">
                                        {l.unit_cost === null
                                            ? '-'
                                            : formatNumber(l.unit_cost)}
                                    </TableCell>
                                    <TableCell className="text-right">
                                        {l.diff_value === null
                                            ? '-'
                                            : formatNumber(l.diff_value)}
                                    </TableCell>
                                    <TableCell className="text-xs">
                                        {l.counted_at} {l.counted_by_name ?? ''}
                                    </TableCell>
                                </TableRow>
                            );
                        })}
                    </TableBody>
                </Table>
                {canDecide && c.state === 'WAITING' && (
                    <Card>
                        <CardHeader>
                            <CardTitle>Keputusan</CardTitle>
                        </CardHeader>
                        <CardContent>
                            <form
                                className="grid gap-3"
                                onSubmit={decide('REJECTED')}
                            >
                                <Field
                                    label="Catatan (wajib untuk menolak)"
                                    htmlFor="notes"
                                    error={errors.notes ?? errors.decision}
                                >
                                    <textarea
                                        id="notes"
                                        className="min-h-16 rounded-md border border-input bg-transparent px-3 py-2 text-sm"
                                        value={form.data.notes}
                                        onChange={(e) =>
                                            form.setData(
                                                'notes',
                                                e.target.value,
                                            )
                                        }
                                        maxLength={2000}
                                    />
                                </Field>
                                <div className="flex gap-2">
                                    <Button
                                        type="button"
                                        onClick={() => decide('APPROVED')()}
                                        disabled={form.processing}
                                        data-test="approve"
                                    >
                                        Setujui
                                    </Button>
                                    <Button
                                        type="submit"
                                        variant="destructive"
                                        disabled={form.processing}
                                        data-test="reject"
                                    >
                                        Tolak
                                    </Button>
                                </div>
                            </form>
                        </CardContent>
                    </Card>
                )}
            </div>
        </>
    );
}

StockCount.layout = {
    breadcrumbs: [
        { title: 'Stok', href: '/stok' },
        { title: 'Stok Opname', href: URL },
        { title: 'Detail', href: URL },
    ],
};
