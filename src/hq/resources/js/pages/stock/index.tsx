import { Head, Link, router } from '@inertiajs/react';
import { Search } from 'lucide-react';
import type { FormEvent } from 'react';
import { useState } from 'react';
import { formatNumber, PageHeader, Pagination } from '@/components/master-data';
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

type Row = {
    node_id: string;
    node_code: string;
    node_name: string;
    product_id: string;
    sku: string;
    name: string;
    category: string | null;
    base_unit: string;
    base_qty: string;
    stock_text: string;
};

type Filters = { node_id: string; category_id: string; q: string };

type Props = {
    filters: Filters;
    items: Paginated<Row>;
    nodes: { id: string; code: string; name: string }[];
    categories: { id: string; name: string }[];
};

const URL = '/stok';

export default function StockIndex({
    filters,
    items,
    nodes,
    categories,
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
            <Head title="Stok" />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title="Stok"
                    description="Stok per toko/gudang dari data yang sudah masuk lewat sinkron (satuan terbesar + sisa satuan dasar, seperti di kasir)."
                    actions={
                        <>
                            <Button variant="outline" asChild>
                                <Link href="/stok/opname">Stok Opname</Link>
                            </Button>
                            <Button variant="outline" asChild>
                                <Link href="/stok/penyesuaian">
                                    Penyesuaian Stok
                                </Link>
                            </Button>
                        </>
                    }
                />
                <form
                    onSubmit={submit}
                    className="flex flex-wrap items-end gap-2"
                >
                    <Input
                        className="w-72"
                        value={form.q}
                        onChange={(e) =>
                            setForm({ ...form, q: e.target.value })
                        }
                        placeholder="Cari SKU, nama, atau barcode"
                        data-test="search-input"
                    />
                    <NativeSelect
                        className="w-56"
                        value={form.node_id}
                        onChange={(e) =>
                            apply({ ...form, node_id: e.target.value })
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
                        value={form.category_id}
                        onChange={(e) =>
                            apply({ ...form, category_id: e.target.value })
                        }
                        aria-label="Kategori"
                    >
                        <option value="">Semua kategori</option>
                        {categories.map((c) => (
                            <option key={c.id} value={c.id}>
                                {c.name}
                            </option>
                        ))}
                    </NativeSelect>
                    <Button type="submit" variant="secondary">
                        <Search className="size-4" /> Cari
                    </Button>
                </form>
                <Table>
                    <TableHeader>
                        <TableRow>
                            <TableHead className="w-28">Node</TableHead>
                            <TableHead className="w-36">Kode Barang</TableHead>
                            <TableHead>Nama Barang</TableHead>
                            <TableHead>Jenis Barang</TableHead>
                            <TableHead>Satuan</TableHead>
                            <TableHead className="text-right">Stok</TableHead>
                            <TableHead className="text-right">
                                Stok (satuan dasar)
                            </TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {items.data.map((r) => (
                            <TableRow key={`${r.node_id}-${r.product_id}`}>
                                <TableCell className="font-mono">
                                    {r.node_code}
                                </TableCell>
                                <TableCell className="font-mono">
                                    {r.sku}
                                </TableCell>
                                <TableCell>
                                    <Link
                                        href={`${URL}/kartu?product=${r.product_id}&node=${r.node_id}`}
                                        className="underline-offset-2 hover:underline"
                                        title="Kartu Stok"
                                    >
                                        {r.name}
                                    </Link>
                                </TableCell>
                                <TableCell>{r.category}</TableCell>
                                <TableCell>{r.base_unit}</TableCell>
                                <TableCell
                                    className={`text-right font-medium ${Number(r.base_qty) < 0 ? 'text-destructive' : ''}`}
                                    data-test="stock-text"
                                >
                                    {r.stock_text}
                                </TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(r.base_qty)}
                                </TableCell>
                            </TableRow>
                        ))}
                        {items.data.length === 0 && (
                            <TableRow>
                                <TableCell
                                    colSpan={7}
                                    className="py-6 text-center text-muted-foreground"
                                >
                                    Belum ada data stok.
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

StockIndex.layout = {
    breadcrumbs: [{ title: 'Stok', href: URL }],
};
