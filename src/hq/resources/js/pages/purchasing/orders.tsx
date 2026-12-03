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

export type ReceiveState = 'NONE' | 'PARTIAL' | 'COMPLETE';

type Order = {
    id: string;
    number: string;
    order_date: string;
    expected_date: string | null;
    status: string;
    supplier_name: string;
    node_code: string;
    node_name: string;
    total: string;
    receive_state: ReceiveState;
};

type Filters = {
    status: string;
    supplier_id: string;
    node_id: string;
    from: string;
    to: string;
    q: string;
};

type Props = {
    filters: Filters;
    orders: Paginated<Order>;
    statuses: Record<string, string>;
    suppliers: { id: string; code: string; name: string }[];
    nodes: { id: string; code: string; name: string }[];
};

const URL = '/pembelian/po';

export const RECEIVE_LABELS: Record<ReceiveState, string> = {
    NONE: 'Belum diterima',
    PARTIAL: 'Diterima sebagian',
    COMPLETE: 'Diterima lengkap',
};

export function StatusBadge({
    status,
    statuses,
}: {
    status: string;
    statuses: Record<string, string>;
}) {
    const variant =
        status === 'SENT'
            ? 'default'
            : status === 'CANCELLED'
              ? 'destructive'
              : 'secondary';
    return (
        <Badge variant={variant} data-test="po-status">
            {statuses[status] ?? status}
        </Badge>
    );
}

export default function PurchaseOrders({
    filters,
    orders,
    statuses,
    suppliers,
    nodes,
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
            <Head title="Purchase Order" />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title="Purchase Order"
                    description="PO draft hanya ada di pusat; PO terkirim turun ke node tujuan untuk Terima Barang."
                    actions={
                        <Button asChild>
                            <Link href={`${URL}/baru`} data-test="new-po">
                                <Plus className="size-4" /> PO Baru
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
                        placeholder="No PO atau supplier"
                    />
                    <NativeSelect
                        className="w-40"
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
                    <NativeSelect
                        className="w-52"
                        value={form.node_id}
                        onChange={(e) =>
                            apply({ ...form, node_id: e.target.value })
                        }
                        aria-label="Node tujuan"
                    >
                        <option value="">Semua toko &amp; gudang</option>
                        {nodes.map((n) => (
                            <option key={n.id} value={n.id}>
                                {n.code} - {n.name}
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
                            <TableHead>No PO</TableHead>
                            <TableHead>Tanggal</TableHead>
                            <TableHead>Supplier</TableHead>
                            <TableHead>Node Tujuan</TableHead>
                            <TableHead>Perkiraan Tiba</TableHead>
                            <TableHead>Status</TableHead>
                            <TableHead>Penerimaan</TableHead>
                            <TableHead className="text-right">Total</TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {orders.data.map((o) => (
                            <TableRow key={o.id} data-test="po-row">
                                <TableCell className="font-mono">
                                    <Link
                                        href={`${URL}/${o.id}`}
                                        className="underline-offset-2 hover:underline"
                                    >
                                        {o.number}
                                    </Link>
                                </TableCell>
                                <TableCell>{o.order_date}</TableCell>
                                <TableCell>{o.supplier_name}</TableCell>
                                <TableCell>
                                    {o.node_code} - {o.node_name}
                                </TableCell>
                                <TableCell>{o.expected_date ?? '-'}</TableCell>
                                <TableCell>
                                    <StatusBadge
                                        status={o.status}
                                        statuses={statuses}
                                    />
                                </TableCell>
                                <TableCell>
                                    {o.status === 'DRAFT'
                                        ? '-'
                                        : RECEIVE_LABELS[o.receive_state]}
                                </TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(o.total)}
                                </TableCell>
                            </TableRow>
                        ))}
                        {orders.data.length === 0 && (
                            <TableRow>
                                <TableCell
                                    colSpan={8}
                                    className="py-6 text-center text-muted-foreground"
                                >
                                    Belum ada PO.
                                </TableCell>
                            </TableRow>
                        )}
                    </TableBody>
                </Table>
                <Pagination page={orders} />
            </div>
        </>
    );
}

PurchaseOrders.layout = {
    breadcrumbs: [
        { title: 'Pembelian', href: '/pembelian' },
        { title: 'Purchase Order', href: URL },
    ],
};
