import { Head, Link, router } from '@inertiajs/react';
import { Plus, Search } from 'lucide-react';
import type { FormEvent } from 'react';
import { useState } from 'react';
import { formatNumber, PageHeader, Pagination } from '@/components/master-data';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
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
import type { Paginated } from '@/types/master-data';

type Invoice = {
    id: number;
    number: string;
    supplier_invoice_no: string | null;
    invoice_date: string;
    due_date: string | null;
    total: string;
    status: string;
    supplier_name: string;
    is_reversal: boolean;
    reversed_by_number: string | null;
};

type Filters = {
    status: string;
    supplier_id: string;
    from: string;
    to: string;
    q: string;
};

type Props = {
    filters: Filters;
    invoices: Paginated<Invoice>;
    statuses: Record<string, string>;
    suppliers: { id: string; code: string; name: string }[];
};

const URL = '/pembelian/faktur';

export function InvoiceStatus({
    status,
    statuses,
    reversal,
    reversedBy,
}: {
    status: string;
    statuses: Record<string, string>;
    reversal?: boolean;
    reversedBy?: string | null;
}) {
    if (reversal) {
        return <Badge variant="outline">Faktur balik</Badge>;
    }
    if (reversedBy) {
        return <Badge variant="outline">Dibalik</Badge>;
    }
    return (
        <Badge
            variant={
                status === 'POSTED'
                    ? 'default'
                    : status === 'CANCELLED'
                      ? 'destructive'
                      : 'secondary'
            }
            data-test="invoice-status"
        >
            {statuses[status] ?? status}
        </Badge>
    );
}

export default function PurchaseInvoices({
    filters,
    invoices,
    statuses,
    suppliers,
}: Props) {
    const [form, setForm] = useState<Filters>(filters);
    const apply = (next: Filters) => {
        setForm(next);
        router.get(URL, next, {
            preserveState: true,
            preserveScroll: true,
            replace: true,
        });
    };
    const submit = (e: FormEvent) => {
        e.preventDefault();
        apply(form);
    };

    return (
        <>
            <Head title="Faktur Pembelian" />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title="Faktur Pembelian"
                    description="Faktur dibuat dari penerimaan barang supplier yang belum difakturkan."
                    actions={
                        <Button asChild>
                            <Link href={`${URL}/baru`}>
                                <Plus className="size-4" /> Faktur Baru
                            </Link>
                        </Button>
                    }
                />
                <form
                    onSubmit={submit}
                    className="flex flex-wrap items-end gap-2"
                >
                    <Input
                        className="w-56"
                        value={form.q}
                        onChange={(e) =>
                            setForm({ ...form, q: e.target.value })
                        }
                        placeholder="No faktur atau supplier"
                    />
                    <NativeSelect
                        className="w-36"
                        value={form.status}
                        onChange={(e) =>
                            apply({ ...form, status: e.target.value })
                        }
                        aria-label="Status"
                    >
                        <option value="">Semua status</option>
                        {Object.entries(statuses).map(([v, l]) => (
                            <option key={v} value={v}>
                                {l}
                            </option>
                        ))}
                    </NativeSelect>
                    <NativeSelect
                        className="w-52"
                        value={form.supplier_id}
                        onChange={(e) =>
                            apply({ ...form, supplier_id: e.target.value })
                        }
                        aria-label="Supplier"
                    >
                        <option value="">Semua supplier</option>
                        {suppliers.map((s) => (
                            <option key={s.id} value={s.id}>
                                {s.name}
                            </option>
                        ))}
                    </NativeSelect>
                    <Input
                        type="date"
                        className="w-40"
                        value={form.from}
                        onChange={(e) =>
                            setForm({ ...form, from: e.target.value })
                        }
                        aria-label="Dari tanggal"
                    />
                    <Input
                        type="date"
                        className="w-40"
                        value={form.to}
                        onChange={(e) =>
                            setForm({ ...form, to: e.target.value })
                        }
                        aria-label="Sampai tanggal"
                    />
                    <Button type="submit" variant="secondary">
                        <Search className="size-4" /> Cari
                    </Button>
                </form>
                <Table>
                    <TableHeader>
                        <TableRow>
                            <TableHead>No Faktur</TableHead>
                            <TableHead>No Faktur Supplier</TableHead>
                            <TableHead>Tanggal</TableHead>
                            <TableHead>Supplier</TableHead>
                            <TableHead>Jatuh Tempo</TableHead>
                            <TableHead>Status</TableHead>
                            <TableHead className="text-right">Total</TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {invoices.data.map((i) => (
                            <TableRow key={i.id} data-test="invoice-row">
                                <TableCell className="font-mono">
                                    <Link
                                        href={`${URL}/${i.id}`}
                                        className="underline-offset-2 hover:underline"
                                    >
                                        {i.number}
                                    </Link>
                                </TableCell>
                                <TableCell>
                                    {i.supplier_invoice_no ?? '-'}
                                </TableCell>
                                <TableCell>{i.invoice_date}</TableCell>
                                <TableCell>{i.supplier_name}</TableCell>
                                <TableCell>{i.due_date ?? '-'}</TableCell>
                                <TableCell>
                                    <InvoiceStatus
                                        status={i.status}
                                        statuses={statuses}
                                        reversal={i.is_reversal}
                                        reversedBy={i.reversed_by_number}
                                    />
                                </TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(i.total)}
                                </TableCell>
                            </TableRow>
                        ))}
                        {invoices.data.length === 0 && (
                            <TableRow>
                                <TableCell
                                    colSpan={7}
                                    className="py-6 text-center text-muted-foreground"
                                >
                                    Belum ada faktur.
                                </TableCell>
                            </TableRow>
                        )}
                    </TableBody>
                </Table>
                <Pagination page={invoices} />
            </div>
        </>
    );
}

PurchaseInvoices.layout = {
    breadcrumbs: [
        { title: 'Pembelian', href: '/pembelian' },
        { title: 'Faktur Pembelian', href: URL },
    ],
};
