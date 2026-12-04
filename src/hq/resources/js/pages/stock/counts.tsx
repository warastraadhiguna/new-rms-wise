import { Head, Link, router } from '@inertiajs/react';
import { PageHeader, Pagination } from '@/components/master-data';
import { Badge } from '@/components/ui/badge';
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

type Count = {
    id: string;
    number: string;
    kind: string;
    scope: string;
    submitted_at: string | null;
    node_code: string;
    location_code: string;
    state: string;
    submitted_by_name: string | null;
    line_count: number;
    diff_count: number;
};

type Filters = { node_id: string; state: string };

type Props = {
    filters: Filters;
    counts: Paginated<Count>;
    states: Record<string, string>;
    nodes: { id: string; code: string; name: string }[];
};

const URL = '/stok/opname';

export function CountState({
    state,
    states,
}: {
    state: string;
    states: Record<string, string>;
}) {
    return (
        <Badge
            variant={
                state === 'WAITING'
                    ? 'default'
                    : state === 'REJECTED'
                      ? 'destructive'
                      : 'secondary'
            }
            data-test="count-state"
        >
            {states[state] ?? state}
        </Badge>
    );
}

export default function StockCounts({ filters, counts, states, nodes }: Props) {
    const apply = (next: Filters) =>
        router.get(URL, next, { preserveState: true, replace: true });

    return (
        <>
            <Head title="Stok Opname" />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title="Stok Opname"
                    description="Hasil opname yang diajukan toko/gudang. Setujui atau tolak; node membuat penyesuaian stok setelah disetujui."
                />
                <div className="flex flex-wrap gap-2">
                    <NativeSelect
                        className="w-56"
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
                        className="w-44"
                        value={filters.state}
                        onChange={(e) =>
                            apply({ ...filters, state: e.target.value })
                        }
                        aria-label="Status"
                    >
                        <option value="">Semua status</option>
                        {Object.entries(states).map(([v, l]) => (
                            <option key={v} value={v}>
                                {l}
                            </option>
                        ))}
                    </NativeSelect>
                </div>
                <Table>
                    <TableHeader>
                        <TableRow>
                            <TableHead>No Opname</TableHead>
                            <TableHead>Node</TableHead>
                            <TableHead>Lokasi</TableHead>
                            <TableHead>Cakupan</TableHead>
                            <TableHead>Diajukan</TableHead>
                            <TableHead className="text-right">Baris</TableHead>
                            <TableHead className="text-right">
                                Selisih
                            </TableHead>
                            <TableHead>Status</TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {counts.data.map((c) => (
                            <TableRow key={c.id} data-test="count-row">
                                <TableCell className="font-mono">
                                    <Link
                                        href={`${URL}/${c.id}`}
                                        className="underline-offset-2 hover:underline"
                                    >
                                        {c.number}
                                    </Link>
                                </TableCell>
                                <TableCell>{c.node_code}</TableCell>
                                <TableCell>{c.location_code}</TableCell>
                                <TableCell>
                                    {c.kind === 'OPENING'
                                        ? 'Stok Awal'
                                        : c.scope === 'FULL'
                                          ? 'Penuh'
                                          : 'Sebagian'}
                                </TableCell>
                                <TableCell>
                                    {c.submitted_at} {c.submitted_by_name ?? ''}
                                </TableCell>
                                <TableCell className="text-right">
                                    {c.line_count}
                                </TableCell>
                                <TableCell className="text-right">
                                    {c.diff_count}
                                </TableCell>
                                <TableCell>
                                    <CountState
                                        state={c.state}
                                        states={states}
                                    />
                                </TableCell>
                            </TableRow>
                        ))}
                        {counts.data.length === 0 && (
                            <TableRow>
                                <TableCell
                                    colSpan={8}
                                    className="py-6 text-center text-muted-foreground"
                                >
                                    Belum ada stok opname.
                                </TableCell>
                            </TableRow>
                        )}
                    </TableBody>
                </Table>
                <Pagination page={counts} />
            </div>
        </>
    );
}

StockCounts.layout = {
    breadcrumbs: [
        { title: 'Stok', href: '/stok' },
        { title: 'Stok Opname', href: URL },
    ],
};
