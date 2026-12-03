import { Head, useForm } from '@inertiajs/react';
import { Trash2 } from 'lucide-react';
import type { FormEvent, KeyboardEvent } from 'react';
import { useState } from 'react';
import { Field, formatNumber, PageHeader } from '@/components/master-data';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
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

type Unit = {
    id: string;
    code: string;
    conversion: string;
    is_default_purchase?: boolean;
    last_price?: string | null;
};

type FoundProduct = { id: string; sku: string; name: string; units: Unit[] };

type Line = {
    product_id: string;
    sku: string;
    name: string;
    product_unit_id: string;
    qty: string;
    unit_price: string;
    units: Unit[];
};

type Order = {
    id: string;
    number: string;
    supplier_id: string;
    sales_rep_id: string | null;
    target_node_id: string;
    order_date: string;
    expected_date: string | null;
    notes: string | null;
};

type Props = {
    order: Order | null;
    lines: Line[];
    today: string;
    suppliers: { id: string; code: string; name: string }[];
    reps: { id: string; supplier_id: string; name: string }[];
    nodes: { id: string; code: string; name: string; type: string }[];
};

const URL = '/pembelian/po';

/** "12.5" * "3" without float drift for display only (the server computes the real amounts). */
function amount(qty: string, price: string): number {
    const q = Number(qty.replace(',', '.'));
    const p = Number(price.replace(',', '.'));
    return Number.isFinite(q) && Number.isFinite(p) ? q * p : 0;
}

export default function PurchaseOrderForm({
    order,
    lines,
    today,
    suppliers,
    reps,
    nodes,
}: Props) {
    const form = useForm({
        supplier_id: order?.supplier_id ?? '',
        sales_rep_id: order?.sales_rep_id ?? '',
        target_node_id: order?.target_node_id ?? '',
        order_date: order?.order_date ?? today,
        expected_date: order?.expected_date ?? '',
        notes: order?.notes ?? '',
        lines: lines.map((l) => ({
            ...l,
            qty: String(Number(l.qty)),
            unit_price: String(Number(l.unit_price)),
        })),
    });
    const [query, setQuery] = useState('');
    const [found, setFound] = useState<FoundProduct[]>([]);
    const [searching, setSearching] = useState(false);
    const errors = form.errors as Record<string, string>;

    const search = async () => {
        if (query.trim() === '') {
            return;
        }
        setSearching(true);
        try {
            const params = new URLSearchParams({
                q: query.trim(),
                supplier_id: form.data.supplier_id,
            });
            const response = await fetch(`${URL}/products?${params}`, {
                headers: { Accept: 'application/json' },
            });
            const products = (await response.json()) as FoundProduct[];
            setFound(products);
            if (products.length === 1) {
                add(products[0]);
            }
        } finally {
            setSearching(false);
        }
    };

    const add = (p: FoundProduct) => {
        const unit = p.units.find((u) => u.is_default_purchase) ?? p.units[0];
        if (!unit) {
            return;
        }
        form.setData('lines', [
            ...form.data.lines,
            {
                product_id: p.id,
                sku: p.sku,
                name: p.name,
                product_unit_id: unit.id,
                qty: '1',
                unit_price: unit.last_price
                    ? String(Number(unit.last_price))
                    : '0',
                units: p.units,
            },
        ]);
        setFound([]);
        setQuery('');
    };

    const setLine = (index: number, patch: Partial<Line>) => {
        form.setData(
            'lines',
            form.data.lines.map((l, i) =>
                i === index ? { ...l, ...patch } : l,
            ),
        );
    };

    const changeUnit = (index: number, unitId: string) => {
        const unit = form.data.lines[index].units.find((u) => u.id === unitId);
        setLine(index, {
            product_unit_id: unitId,
            ...(unit?.last_price
                ? { unit_price: String(Number(unit.last_price)) }
                : {}),
        });
    };

    const onSearchKey = (e: KeyboardEvent<HTMLInputElement>) => {
        if (e.key === 'Enter') {
            e.preventDefault();
            void search();
        }
    };

    const submit = (e: FormEvent) => {
        e.preventDefault();
        form.transform((data) => ({
            ...data,
            lines: data.lines.map((l) => ({
                product_unit_id: l.product_unit_id,
                qty: l.qty.replace(',', '.'),
                unit_price: l.unit_price.replace(',', '.'),
            })),
        }));
        if (order) {
            form.put(`${URL}/${order.id}`);
        } else {
            form.post(URL);
        }
    };

    const total = form.data.lines.reduce(
        (sum, l) => sum + amount(l.qty, l.unit_price),
        0,
    );
    const supplierReps = reps.filter(
        (r) => r.supplier_id === form.data.supplier_id,
    );

    return (
        <>
            <Head title={order ? `Ubah ${order.number}` : 'PO Baru'} />
            <form onSubmit={submit} className="flex flex-col gap-4 p-4">
                <PageHeader
                    title={order ? `Ubah PO ${order.number}` : 'PO Baru'}
                    description="Disimpan sebagai draft; kirim dari halaman PO agar turun ke node tujuan."
                    actions={
                        <Button
                            type="submit"
                            disabled={form.processing}
                            data-test="save-po"
                        >
                            Simpan Draft
                        </Button>
                    }
                />
                <Card>
                    <CardContent className="grid gap-3 pt-6 sm:grid-cols-3">
                        <Field
                            label="Supplier"
                            htmlFor="supplier_id"
                            error={errors.supplier_id}
                        >
                            <NativeSelect
                                id="supplier_id"
                                value={form.data.supplier_id}
                                onChange={(e) => {
                                    form.setData((d) => ({
                                        ...d,
                                        supplier_id: e.target.value,
                                        sales_rep_id: '',
                                    }));
                                }}
                            >
                                <option value="">Pilih supplier</option>
                                {suppliers.map((s) => (
                                    <option key={s.id} value={s.id}>
                                        {s.code} - {s.name}
                                    </option>
                                ))}
                            </NativeSelect>
                        </Field>
                        <Field
                            label="Salesman"
                            htmlFor="sales_rep_id"
                            error={errors.sales_rep_id}
                        >
                            <NativeSelect
                                id="sales_rep_id"
                                value={form.data.sales_rep_id}
                                onChange={(e) =>
                                    form.setData('sales_rep_id', e.target.value)
                                }
                            >
                                <option value="">-</option>
                                {supplierReps.map((r) => (
                                    <option key={r.id} value={r.id}>
                                        {r.name}
                                    </option>
                                ))}
                            </NativeSelect>
                        </Field>
                        <Field
                            label="Node tujuan (gudang/toko)"
                            htmlFor="target_node_id"
                            error={errors.target_node_id}
                        >
                            <NativeSelect
                                id="target_node_id"
                                value={form.data.target_node_id}
                                onChange={(e) =>
                                    form.setData(
                                        'target_node_id',
                                        e.target.value,
                                    )
                                }
                            >
                                <option value="">Pilih node</option>
                                {nodes.map((n) => (
                                    <option key={n.id} value={n.id}>
                                        {n.code} - {n.name}
                                    </option>
                                ))}
                            </NativeSelect>
                        </Field>
                        <Field
                            label="Tanggal PO"
                            htmlFor="order_date"
                            error={errors.order_date}
                        >
                            <Input
                                id="order_date"
                                type="date"
                                value={form.data.order_date}
                                onChange={(e) =>
                                    form.setData('order_date', e.target.value)
                                }
                            />
                        </Field>
                        <Field
                            label="Perkiraan tiba"
                            htmlFor="expected_date"
                            error={errors.expected_date}
                        >
                            <Input
                                id="expected_date"
                                type="date"
                                value={form.data.expected_date}
                                onChange={(e) =>
                                    form.setData(
                                        'expected_date',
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
                                    form.setData('notes', e.target.value)
                                }
                                maxLength={2000}
                            />
                        </Field>
                    </CardContent>
                </Card>
                <Card>
                    <CardHeader>
                        <CardTitle>Barang</CardTitle>
                    </CardHeader>
                    <CardContent className="grid gap-3">
                        <div className="flex flex-wrap gap-2">
                            <Input
                                className="w-80"
                                value={query}
                                onChange={(e) => setQuery(e.target.value)}
                                onKeyDown={onSearchKey}
                                placeholder="Scan barcode, SKU, atau nama lalu Enter"
                                data-test="product-search"
                            />
                            <Button
                                type="button"
                                variant="secondary"
                                onClick={() => void search()}
                                disabled={searching}
                            >
                                Cari
                            </Button>
                        </div>
                        {found.length > 1 && (
                            <ul className="max-h-60 overflow-auto rounded-md border text-sm">
                                {found.map((p) => (
                                    <li key={p.id}>
                                        <button
                                            type="button"
                                            className="w-full px-3 py-1.5 text-left hover:bg-muted"
                                            onClick={() => add(p)}
                                        >
                                            <span className="font-mono">
                                                {p.sku}
                                            </span>{' '}
                                            {p.name}
                                        </button>
                                    </li>
                                ))}
                            </ul>
                        )}
                        {errors.lines && (
                            <p className="text-sm text-destructive">
                                {errors.lines}
                            </p>
                        )}
                        <Table>
                            <TableHeader>
                                <TableRow>
                                    <TableHead className="w-10">No</TableHead>
                                    <TableHead>Barang</TableHead>
                                    <TableHead className="w-32">
                                        Satuan
                                    </TableHead>
                                    <TableHead className="w-32 text-right">
                                        Qty
                                    </TableHead>
                                    <TableHead className="w-40 text-right">
                                        Harga Beli
                                    </TableHead>
                                    <TableHead className="w-40 text-right">
                                        Jumlah
                                    </TableHead>
                                    <TableHead className="w-10" />
                                </TableRow>
                            </TableHeader>
                            <TableBody>
                                {form.data.lines.map((l, i) => (
                                    <TableRow
                                        key={`${l.product_id}-${i}`}
                                        data-test="po-line"
                                    >
                                        <TableCell>{i + 1}</TableCell>
                                        <TableCell>
                                            <span className="font-mono">
                                                {l.sku}
                                            </span>{' '}
                                            {l.name}
                                            {errors[
                                                `lines.${i}.product_unit_id`
                                            ] && (
                                                <p className="text-xs text-destructive">
                                                    {
                                                        errors[
                                                            `lines.${i}.product_unit_id`
                                                        ]
                                                    }
                                                </p>
                                            )}
                                        </TableCell>
                                        <TableCell>
                                            <NativeSelect
                                                value={l.product_unit_id}
                                                onChange={(e) =>
                                                    changeUnit(
                                                        i,
                                                        e.target.value,
                                                    )
                                                }
                                                aria-label="Satuan"
                                            >
                                                {l.units.map((u) => (
                                                    <option
                                                        key={u.id}
                                                        value={u.id}
                                                    >
                                                        {u.code} (
                                                        {formatNumber(
                                                            u.conversion,
                                                        )}
                                                        )
                                                    </option>
                                                ))}
                                            </NativeSelect>
                                        </TableCell>
                                        <TableCell>
                                            <Input
                                                className="text-right"
                                                inputMode="decimal"
                                                value={l.qty}
                                                onChange={(e) =>
                                                    setLine(i, {
                                                        qty: e.target.value,
                                                    })
                                                }
                                                aria-label="Qty"
                                            />
                                            {errors[`lines.${i}.qty`] && (
                                                <p className="text-xs text-destructive">
                                                    {errors[`lines.${i}.qty`]}
                                                </p>
                                            )}
                                        </TableCell>
                                        <TableCell>
                                            <Input
                                                className="text-right"
                                                inputMode="decimal"
                                                value={l.unit_price}
                                                onChange={(e) =>
                                                    setLine(i, {
                                                        unit_price:
                                                            e.target.value,
                                                    })
                                                }
                                                aria-label="Harga beli"
                                            />
                                            {errors[
                                                `lines.${i}.unit_price`
                                            ] && (
                                                <p className="text-xs text-destructive">
                                                    {
                                                        errors[
                                                            `lines.${i}.unit_price`
                                                        ]
                                                    }
                                                </p>
                                            )}
                                        </TableCell>
                                        <TableCell className="text-right">
                                            {formatNumber(
                                                amount(l.qty, l.unit_price),
                                            )}
                                        </TableCell>
                                        <TableCell>
                                            <Button
                                                type="button"
                                                variant="ghost"
                                                size="icon"
                                                onClick={() =>
                                                    form.setData(
                                                        'lines',
                                                        form.data.lines.filter(
                                                            (_, j) => j !== i,
                                                        ),
                                                    )
                                                }
                                                aria-label="Hapus baris"
                                            >
                                                <Trash2 className="size-4" />
                                            </Button>
                                        </TableCell>
                                    </TableRow>
                                ))}
                                <TableRow>
                                    <TableCell
                                        colSpan={5}
                                        className="text-right font-medium"
                                    >
                                        Total
                                    </TableCell>
                                    <TableCell className="text-right font-medium">
                                        {formatNumber(total)}
                                    </TableCell>
                                    <TableCell />
                                </TableRow>
                            </TableBody>
                        </Table>
                    </CardContent>
                </Card>
            </form>
        </>
    );
}

PurchaseOrderForm.layout = {
    breadcrumbs: [
        { title: 'Pembelian', href: '/pembelian' },
        { title: 'Purchase Order', href: URL },
        { title: 'Form PO', href: URL },
    ],
};
