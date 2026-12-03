import { Head, router } from '@inertiajs/react';
import type { FormEvent } from 'react';
import { useState } from 'react';
import { formatNumber, PageHeader } from '@/components/master-data';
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

type CardRow = {
    id: string;
    occurred_at: string;
    doc_type: string;
    doc_label: string;
    doc_number: string | null;
    user_name: string | null;
    location_code: string;
    expiry_date: string | null;
    qty_in: string;
    qty_out: string;
    balance: string;
};

type StockCard = {
    product: {
        id: string;
        sku: string;
        name: string;
        base_unit: string;
        allow_decimal: boolean;
    };
    node: { id: string; code: string; name: string; timezone: string };
    from: string;
    to: string;
    location_id: string | null;
    opening: string;
    total_in: string;
    total_out: string;
    closing: string;
    total_rows: number;
    page: number;
    per_page: number;
    rows: CardRow[];
};

type Props = {
    card: StockCard;
    locations: { id: string; code: string; name: string }[];
};

const zero = (v: string) => (Number(v) === 0 ? '' : formatNumber(v));

export default function StockCardPage({ card, locations }: Props) {
    const [range, setRange] = useState({
        from: card.from,
        to: card.to,
        location: card.location_id ?? '',
    });
    const pages = Math.max(1, Math.ceil(card.total_rows / card.per_page));

    const load = (page: number, next = range) =>
        router.get(
            '/stok/kartu',
            {
                product: card.product.id,
                node: card.node.id,
                from: next.from,
                to: next.to,
                location: next.location,
                page,
            },
            { preserveScroll: true, replace: true },
        );

    const submit = (e: FormEvent) => {
        e.preventDefault();
        load(1);
    };

    return (
        <>
            <Head title={`Kartu Stok ${card.product.sku}`} />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title={`Kartu Stok: ${card.product.sku} - ${card.product.name}`}
                    description={`${card.node.code} - ${card.node.name} · satuan ${card.product.base_unit} · waktu ${card.node.timezone}`}
                />
                <form
                    onSubmit={submit}
                    className="flex flex-wrap items-end gap-2"
                >
                    <label className="grid gap-1 text-sm">
                        Dari
                        <Input
                            type="date"
                            value={range.from}
                            onChange={(e) =>
                                setRange({ ...range, from: e.target.value })
                            }
                        />
                    </label>
                    <label className="grid gap-1 text-sm">
                        Sampai
                        <Input
                            type="date"
                            value={range.to}
                            onChange={(e) =>
                                setRange({ ...range, to: e.target.value })
                            }
                        />
                    </label>
                    <label className="grid gap-1 text-sm">
                        Lokasi
                        <NativeSelect
                            className="w-48"
                            value={range.location}
                            onChange={(e) =>
                                setRange({ ...range, location: e.target.value })
                            }
                        >
                            <option value="">Semua lokasi</option>
                            {locations.map((l) => (
                                <option key={l.id} value={l.id}>
                                    {l.code} - {l.name}
                                </option>
                            ))}
                        </NativeSelect>
                    </label>
                    <Button type="submit" variant="secondary">
                        Tampilkan
                    </Button>
                </form>
                <Table>
                    <TableHeader>
                        <TableRow>
                            <TableHead>Tanggal</TableHead>
                            <TableHead>Jenis Dokumen</TableHead>
                            <TableHead>No Dokumen</TableHead>
                            <TableHead>Oleh</TableHead>
                            <TableHead>Lokasi</TableHead>
                            <TableHead>Tanggal Expired</TableHead>
                            <TableHead className="text-right">Masuk</TableHead>
                            <TableHead className="text-right">Keluar</TableHead>
                            <TableHead className="text-right">Saldo</TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {card.page === 1 && (
                            <TableRow className="bg-muted/40">
                                <TableCell colSpan={8} className="font-medium">
                                    Saldo Awal
                                </TableCell>
                                <TableCell
                                    className="text-right font-medium"
                                    data-test="opening"
                                >
                                    {formatNumber(card.opening)}
                                </TableCell>
                            </TableRow>
                        )}
                        {card.rows.map((r) => (
                            <TableRow key={r.id}>
                                <TableCell className="whitespace-nowrap">
                                    {r.occurred_at}
                                </TableCell>
                                <TableCell>{r.doc_label}</TableCell>
                                <TableCell className="font-mono">
                                    {r.doc_number}
                                </TableCell>
                                <TableCell>{r.user_name}</TableCell>
                                <TableCell>{r.location_code}</TableCell>
                                <TableCell>{r.expiry_date}</TableCell>
                                <TableCell className="text-right">
                                    {zero(r.qty_in)}
                                </TableCell>
                                <TableCell className="text-right">
                                    {zero(r.qty_out)}
                                </TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(r.balance)}
                                </TableCell>
                            </TableRow>
                        ))}
                        <TableRow className="bg-muted/40 font-medium">
                            <TableCell colSpan={6}>
                                Total / Saldo Akhir
                            </TableCell>
                            <TableCell className="text-right">
                                {formatNumber(card.total_in)}
                            </TableCell>
                            <TableCell className="text-right">
                                {formatNumber(card.total_out)}
                            </TableCell>
                            <TableCell
                                className="text-right"
                                data-test="closing"
                            >
                                {formatNumber(card.closing)}
                            </TableCell>
                        </TableRow>
                    </TableBody>
                </Table>
                {pages > 1 && (
                    <div className="flex items-center gap-2 text-sm">
                        <Button
                            variant="outline"
                            size="sm"
                            disabled={card.page <= 1}
                            onClick={() => load(card.page - 1)}
                        >
                            Sebelumnya
                        </Button>
                        <span>
                            Halaman {card.page} dari {pages} ({card.total_rows}{' '}
                            baris)
                        </span>
                        <Button
                            variant="outline"
                            size="sm"
                            disabled={card.page >= pages}
                            onClick={() => load(card.page + 1)}
                        >
                            Berikutnya
                        </Button>
                    </div>
                )}
            </div>
        </>
    );
}

StockCardPage.layout = {
    breadcrumbs: [
        { title: 'Stok', href: '/stok' },
        { title: 'Kartu Stok', href: '/stok' },
    ],
};
