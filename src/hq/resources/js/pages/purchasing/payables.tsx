import { Head, Link, router } from '@inertiajs/react';
import { Search } from 'lucide-react';
import type { FormEvent } from 'react';
import { useState } from 'react';
import { formatNumber, PageHeader } from '@/components/master-data';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import {
    Table,
    TableBody,
    TableCell,
    TableHead,
    TableHeader,
    TableRow,
} from '@/components/ui/table';

export type DueState = 'OVERDUE' | 'DUE_SOON' | 'OPEN' | 'PAID';

type SupplierRow = {
    supplier_id: string;
    code: string;
    name: string;
    invoice_count: number;
    total: string;
    paid: string;
    outstanding: string;
    overdue: string;
    next_due: string | null;
    due_state: DueState;
};

type Props = {
    q: string;
    suppliers: SupplierRow[];
    due: {
        overdue_count: number;
        overdue_amount: string;
        soon_count: number;
        soon_amount: string;
    };
    today: string;
};

const URL = '/pembelian/hutang';

/** Overdue red, due within 7 days amber. */
export const DUE_CLASS: Record<DueState, string> = {
    OVERDUE: 'font-semibold text-destructive',
    DUE_SOON: 'font-medium text-amber-600',
    OPEN: '',
    PAID: 'text-muted-foreground',
};

export default function Payables({ q, suppliers, due, today }: Props) {
    const [query, setQuery] = useState(q);
    const submit = (e: FormEvent) => {
        e.preventDefault();
        router.get(URL, { q: query }, { preserveState: true, replace: true });
    };

    return (
        <>
            <Head title="Hutang" />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title="Hutang"
                    description={`Hutang ke supplier dari faktur yang sudah diposting (hari ini ${today}).`}
                />
                <div className="grid gap-3 sm:grid-cols-2">
                    <Card>
                        <CardHeader>
                            <CardTitle>Lewat jatuh tempo</CardTitle>
                        </CardHeader>
                        <CardContent className={DUE_CLASS.OVERDUE}>
                            {due.overdue_count} faktur · Rp{' '}
                            {formatNumber(due.overdue_amount)}
                        </CardContent>
                    </Card>
                    <Card>
                        <CardHeader>
                            <CardTitle>Jatuh tempo 7 hari ke depan</CardTitle>
                        </CardHeader>
                        <CardContent className={DUE_CLASS.DUE_SOON}>
                            {due.soon_count} faktur · Rp{' '}
                            {formatNumber(due.soon_amount)}
                        </CardContent>
                    </Card>
                </div>
                <form onSubmit={submit} className="flex gap-2">
                    <Input
                        className="w-72"
                        value={query}
                        onChange={(e) => setQuery(e.target.value)}
                        placeholder="Cari supplier"
                    />
                    <Button type="submit" variant="secondary">
                        <Search className="size-4" /> Cari
                    </Button>
                </form>
                <Table>
                    <TableHeader>
                        <TableRow>
                            <TableHead>Supplier</TableHead>
                            <TableHead className="text-right">Faktur</TableHead>
                            <TableHead className="text-right">Total</TableHead>
                            <TableHead className="text-right">
                                Sudah Dibayar
                            </TableHead>
                            <TableHead className="text-right">Sisa</TableHead>
                            <TableHead className="text-right">
                                Lewat Tempo
                            </TableHead>
                            <TableHead>Jatuh Tempo Terdekat</TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {suppliers.map((s) => (
                            <TableRow
                                key={s.supplier_id}
                                data-test="payable-row"
                            >
                                <TableCell>
                                    <Link
                                        href={`${URL}/${s.supplier_id}`}
                                        className="underline-offset-2 hover:underline"
                                    >
                                        {s.code} - {s.name}
                                    </Link>
                                </TableCell>
                                <TableCell className="text-right">
                                    {s.invoice_count}
                                </TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(s.total)}
                                </TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(s.paid)}
                                </TableCell>
                                <TableCell className="text-right font-medium">
                                    {formatNumber(s.outstanding)}
                                </TableCell>
                                <TableCell
                                    className={`text-right ${Number(s.overdue) > 0 ? DUE_CLASS.OVERDUE : ''}`}
                                >
                                    {Number(s.overdue) > 0
                                        ? formatNumber(s.overdue)
                                        : '-'}
                                </TableCell>
                                <TableCell
                                    className={DUE_CLASS[s.due_state]}
                                    data-test="due-state"
                                >
                                    {s.next_due ?? '-'}
                                </TableCell>
                            </TableRow>
                        ))}
                        {suppliers.length === 0 && (
                            <TableRow>
                                <TableCell
                                    colSpan={7}
                                    className="py-6 text-center text-muted-foreground"
                                >
                                    Tidak ada hutang.
                                </TableCell>
                            </TableRow>
                        )}
                    </TableBody>
                </Table>
            </div>
        </>
    );
}

Payables.layout = {
    breadcrumbs: [
        { title: 'Pembelian', href: '/pembelian' },
        { title: 'Hutang', href: URL },
    ],
};
