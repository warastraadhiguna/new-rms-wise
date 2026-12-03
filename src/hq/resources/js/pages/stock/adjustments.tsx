import { Head, router } from '@inertiajs/react';
import { formatNumber, PageHeader, Pagination } from '@/components/master-data';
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

type Adjustment = {
    id: string;
    number: string;
    adjusted_at: string;
    notes: string | null;
    node_code: string;
    location_code: string;
    reason_name: string;
    created_by_name: string | null;
    approved_by_name: string | null;
    stock_count_number: string | null;
    lines: {
        sku: string;
        name: string;
        base_unit: string;
        expiry_date: string | null;
        base_qty: string;
    }[];
};

type Filters = { node_id: string; reason_id: string; from: string; to: string };

type Props = {
    filters: Filters;
    adjustments: Paginated<Adjustment>;
    nodes: { id: string; code: string; name: string }[];
    reasons: { id: string; name: string }[];
};

const URL = '/stok/penyesuaian';

/** Penyesuaian Stok of every node (manual and from approved counts), for supervision. */
export default function StockAdjustments({
    filters,
    adjustments,
    nodes,
    reasons,
}: Props) {
    const apply = (next: Filters) =>
        router.get(URL, next, { preserveState: true, replace: true });

    return (
        <>
            <Head title="Penyesuaian Stok" />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title="Penyesuaian Stok"
                    description="Penyesuaian dari toko/gudang: manual (hilang, rusak, dibuang, kedaluwarsa) dan hasil stok opname yang disetujui."
                />
                <div className="flex flex-wrap gap-2">
                    <NativeSelect
                        className="w-52"
                        value={filters.node_id}
                        onChange={(e) =>
                            apply({ ...filters, node_id: e.target.value })
                        }
                        aria-label="Node"
                    >
                        <option value="">Semua toko &amp; gudang</option>
                        {nodes.map((n) => (
                            <option key={n.id} value={n.id}>
                                {n.code} - {n.name}
                            </option>
                        ))}
                    </NativeSelect>
                    <NativeSelect
                        className="w-52"
                        value={filters.reason_id}
                        onChange={(e) =>
                            apply({ ...filters, reason_id: e.target.value })
                        }
                        aria-label="Alasan"
                    >
                        <option value="">Semua alasan</option>
                        {reasons.map((r) => (
                            <option key={r.id} value={r.id}>
                                {r.name}
                            </option>
                        ))}
                    </NativeSelect>
                    <Input
                        type="date"
                        className="w-40"
                        value={filters.from}
                        onChange={(e) =>
                            apply({ ...filters, from: e.target.value })
                        }
                        aria-label="Dari tanggal"
                    />
                    <Input
                        type="date"
                        className="w-40"
                        value={filters.to}
                        onChange={(e) =>
                            apply({ ...filters, to: e.target.value })
                        }
                        aria-label="Sampai tanggal"
                    />
                </div>
                <Table>
                    <TableHeader>
                        <TableRow>
                            <TableHead>No</TableHead>
                            <TableHead>Tanggal</TableHead>
                            <TableHead>Node / Lokasi</TableHead>
                            <TableHead>Alasan</TableHead>
                            <TableHead>Barang</TableHead>
                            <TableHead>Keterangan</TableHead>
                            <TableHead>Oleh</TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {adjustments.data.map((a) => (
                            <TableRow key={a.id} data-test="adjustment-row">
                                <TableCell className="font-mono text-xs">
                                    {a.number}
                                </TableCell>
                                <TableCell>{a.adjusted_at}</TableCell>
                                <TableCell>
                                    {a.node_code} / {a.location_code}
                                </TableCell>
                                <TableCell>
                                    {a.reason_name}
                                    {a.stock_count_number && (
                                        <div className="text-xs text-muted-foreground">
                                            Opname {a.stock_count_number}
                                        </div>
                                    )}
                                </TableCell>
                                <TableCell className="text-xs">
                                    {a.lines.map((l, i) => (
                                        <div key={i}>
                                            <span className="font-mono">
                                                {l.sku}
                                            </span>{' '}
                                            {l.name}
                                            {l.expiry_date
                                                ? ` (exp ${l.expiry_date})`
                                                : ''}
                                            :{' '}
                                            <span
                                                className={
                                                    Number(l.base_qty) < 0
                                                        ? 'text-destructive'
                                                        : 'text-green-700 dark:text-green-400'
                                                }
                                            >
                                                {Number(l.base_qty) > 0
                                                    ? '+'
                                                    : ''}
                                                {formatNumber(l.base_qty)}{' '}
                                                {l.base_unit}
                                            </span>
                                        </div>
                                    ))}
                                </TableCell>
                                <TableCell>{a.notes ?? '-'}</TableCell>
                                <TableCell className="text-xs">
                                    {a.created_by_name ?? ''}
                                    {a.approved_by_name && (
                                        <div>
                                            Disetujui {a.approved_by_name}
                                        </div>
                                    )}
                                </TableCell>
                            </TableRow>
                        ))}
                        {adjustments.data.length === 0 && (
                            <TableRow>
                                <TableCell
                                    colSpan={7}
                                    className="py-6 text-center text-muted-foreground"
                                >
                                    Tidak ada penyesuaian pada periode ini.
                                </TableCell>
                            </TableRow>
                        )}
                    </TableBody>
                </Table>
                <Pagination page={adjustments} />
            </div>
        </>
    );
}

StockAdjustments.layout = {
    breadcrumbs: [
        { title: 'Stok', href: '/stok' },
        { title: 'Penyesuaian Stok', href: URL },
    ],
};
