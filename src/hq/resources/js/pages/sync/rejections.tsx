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

export type RejectionRow = {
    id: number;
    node_code: string;
    node_name: string;
    doc_type: string;
    doc_id: string;
    doc_number: string | null;
    code: string;
    message: string;
    attempts: number;
    last_rejected_at: string;
    resolution: string | null;
    resolved_at: string | null;
    resolved_by_name: string | null;
};

type Filters = { status: string; node_id: string };

type Props = {
    filters: Filters;
    items: Paginated<RejectionRow>;
    nodes: { id: string; code: string; name: string }[];
};

const URL = '/sinkron/gagal';

export const DOC_TYPES: Record<string, string> = {
    SALE: 'Penjualan',
    SALE_VOID: 'Void penjualan',
    SALE_RETURN: 'Retur',
    CASHIER_SHIFT: 'Shift kasir',
    CART_CANCELLATION: 'Batal transaksi',
    LOCATION_TRANSFER: 'Mutasi lokasi',
    STOCK_ADJUSTMENT: 'Penyesuaian stok',
};

export function ResolutionBadge({
    row,
}: {
    row: Pick<RejectionRow, 'resolution'>;
}) {
    if (row.resolution === null) {
        return <Badge className="bg-red-600 text-white">Belum ditangani</Badge>;
    }
    return (
        <Badge variant="secondary">
            {row.resolution === 'ACCEPTED_LATER'
                ? 'Diterima setelah kirim ulang'
                : 'Sudah ditangani'}
        </Badge>
    );
}

export default function SyncRejections({ filters, items, nodes }: Props) {
    const apply = (next: Filters) =>
        router.get(URL, next, {
            preserveState: true,
            preserveScroll: true,
            replace: true,
        });

    return (
        <>
            <Head title="Dokumen Gagal Sinkron" />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title="Dokumen Gagal Sinkron"
                    description="Dokumen dari toko/gudang yang ditolak pusat secara permanen. Tidak pernah dihapus: perbaiki penyebabnya, minta node mengirim ulang, atau tandai sudah ditangani."
                />
                <div className="flex flex-wrap gap-2">
                    <NativeSelect
                        className="w-48"
                        value={filters.status}
                        onChange={(e) =>
                            apply({ ...filters, status: e.target.value })
                        }
                        aria-label="Status"
                    >
                        <option value="open">Belum ditangani</option>
                        <option value="resolved">Sudah ditangani</option>
                        <option value="all">Semua</option>
                    </NativeSelect>
                    <NativeSelect
                        className="w-56"
                        value={filters.node_id}
                        onChange={(e) =>
                            apply({ ...filters, node_id: e.target.value })
                        }
                        aria-label="Node"
                    >
                        <option value="">Semua node</option>
                        {nodes.map((n) => (
                            <option key={n.id} value={n.id}>
                                {n.code} - {n.name}
                            </option>
                        ))}
                    </NativeSelect>
                </div>
                <Table>
                    <TableHeader>
                        <TableRow>
                            <TableHead className="w-36">
                                Terakhir ditolak
                            </TableHead>
                            <TableHead className="w-24">Node</TableHead>
                            <TableHead>Jenis</TableHead>
                            <TableHead>Nomor</TableHead>
                            <TableHead>Alasan</TableHead>
                            <TableHead className="w-20 text-right">
                                Kali
                            </TableHead>
                            <TableHead className="w-44">Status</TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {items.data.map((r) => (
                            <TableRow key={r.id}>
                                <TableCell className="whitespace-nowrap">
                                    {r.last_rejected_at}
                                </TableCell>
                                <TableCell className="font-mono">
                                    {r.node_code}
                                </TableCell>
                                <TableCell>
                                    {DOC_TYPES[r.doc_type] ?? r.doc_type}
                                </TableCell>
                                <TableCell className="font-mono">
                                    <Link
                                        href={`${URL}/${r.id}`}
                                        className="underline"
                                        data-test="rejection-link"
                                    >
                                        {r.doc_number ?? r.doc_id.slice(0, 13)}
                                    </Link>
                                </TableCell>
                                <TableCell className="max-w-md">
                                    <span className="font-mono text-xs">
                                        {r.code}
                                    </span>
                                    <span
                                        className="block truncate text-sm"
                                        title={r.message}
                                    >
                                        {r.message}
                                    </span>
                                </TableCell>
                                <TableCell className="text-right">
                                    {r.attempts}
                                </TableCell>
                                <TableCell>
                                    <ResolutionBadge row={r} />
                                </TableCell>
                            </TableRow>
                        ))}
                        {items.data.length === 0 && (
                            <TableRow>
                                <TableCell
                                    colSpan={7}
                                    className="py-6 text-center text-muted-foreground"
                                >
                                    Tidak ada dokumen gagal.
                                </TableCell>
                            </TableRow>
                        )}
                    </TableBody>
                </Table>
                <Pagination page={items} />
            </div>
        </>
    );
}

SyncRejections.layout = {
    breadcrumbs: [
        { title: 'Pengaturan', href: '/pengaturan' },
        { title: 'Dokumen Gagal Sinkron', href: URL },
    ],
};
