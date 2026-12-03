import { Head, Link, useForm } from '@inertiajs/react';
import type { FormEvent } from 'react';
import { Field, formatNumber, PageHeader } from '@/components/master-data';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import {
    Table,
    TableBody,
    TableCell,
    TableHead,
    TableHeader,
    TableRow,
} from '@/components/ui/table';

type Item = {
    product_id: string;
    sku: string;
    name: string;
    base_unit: string;
    base_unit_id: string;
    old_cost: string | null;
    new_cost: string;
    change_pct: string | null;
    price: string | null;
    margin_pct: string | null;
    old_margin_pct: string | null;
    suggested_price: string | null;
};

type Props = {
    invoice: { id: number; number: string; status: string };
    items: Item[];
    today: string;
    canSetPrices: boolean;
};

const URL = '/pembelian/faktur';

/** "Wizard Harga": purchase cost up/down after posting, margin on today's selling price, new prices only on request. */
export default function InvoicePrices({
    invoice,
    items,
    today,
    canSetPrices,
}: Props) {
    const form = useForm({
        effective_from: today,
        rows: items.map((i) => ({
            product_unit_id: i.base_unit_id,
            selected: false,
            price: i.suggested_price
                ? String(Number(i.suggested_price))
                : i.price
                  ? String(Number(i.price))
                  : '',
        })),
    });
    const errors = form.errors as Record<string, string>;
    const selected = form.data.rows.filter((r) => r.selected);

    const submit = (e: FormEvent) => {
        e.preventDefault();
        if (
            !window.confirm(
                `Buat ${selected.length} harga jual baru, berlaku ${form.data.effective_from}?`,
            )
        ) {
            return;
        }
        form.transform((d) => ({
            effective_from: d.effective_from,
            items: d.rows
                .filter((r) => r.selected)
                .map((r) => ({
                    product_unit_id: r.product_unit_id,
                    price: r.price.replace(',', '.'),
                })),
        }));
        form.post(`${URL}/${invoice.id}/harga`);
    };

    const marginOf = (price: string, cost: string) => {
        const p = Number(price.replace(',', '.'));
        return p > 0 ? (((p - Number(cost)) / p) * 100).toFixed(2) : null;
    };

    return (
        <>
            <Head title={`Harga beli berubah — ${invoice.number}`} />
            <form onSubmit={submit} className="flex flex-col gap-4 p-4">
                <PageHeader
                    title="Harga Beli Berubah"
                    description={`Faktur ${invoice.number}: HPP per satuan dasar dibanding faktur sebelumnya, dan margin terhadap harga jual sekarang. Tidak ada yang berubah sebelum Anda memilih dan menyimpan.`}
                    actions={
                        <Button variant="outline" asChild>
                            <Link href={`${URL}/${invoice.id}`}>
                                Kembali ke faktur
                            </Link>
                        </Button>
                    }
                />
                {items.length === 0 ? (
                    <p
                        className="text-sm text-muted-foreground"
                        data-test="no-changes"
                    >
                        Tidak ada harga beli yang berubah.
                    </p>
                ) : (
                    <>
                        {errors.items && (
                            <p className="text-sm text-destructive">
                                {errors.items}
                            </p>
                        )}
                        <Table>
                            <TableHeader>
                                <TableRow>
                                    {canSetPrices && (
                                        <TableHead className="w-8" />
                                    )}
                                    <TableHead>Barang</TableHead>
                                    <TableHead>Satuan</TableHead>
                                    <TableHead className="text-right">
                                        HPP Lama
                                    </TableHead>
                                    <TableHead className="text-right">
                                        HPP Baru
                                    </TableHead>
                                    <TableHead className="text-right">
                                        Naik/Turun
                                    </TableHead>
                                    <TableHead className="text-right">
                                        Harga Jual
                                    </TableHead>
                                    <TableHead className="text-right">
                                        Margin
                                    </TableHead>
                                    {canSetPrices && (
                                        <TableHead className="w-40 text-right">
                                            Harga Jual Baru
                                        </TableHead>
                                    )}
                                    {canSetPrices && (
                                        <TableHead className="text-right">
                                            Margin Baru
                                        </TableHead>
                                    )}
                                </TableRow>
                            </TableHeader>
                            <TableBody>
                                {items.map((it, i) => {
                                    const row = form.data.rows[i];
                                    const up =
                                        it.change_pct !== null &&
                                        Number(it.change_pct) > 0;
                                    return (
                                        <TableRow
                                            key={it.product_id}
                                            data-test="price-change"
                                        >
                                            {canSetPrices && (
                                                <TableCell>
                                                    <input
                                                        type="checkbox"
                                                        checked={row.selected}
                                                        onChange={(e) =>
                                                            form.setData(
                                                                'rows',
                                                                form.data.rows.map(
                                                                    (r, j) =>
                                                                        j === i
                                                                            ? {
                                                                                  ...r,
                                                                                  selected:
                                                                                      e
                                                                                          .target
                                                                                          .checked,
                                                                              }
                                                                            : r,
                                                                ),
                                                            )
                                                        }
                                                        aria-label={`Pilih ${it.name}`}
                                                    />
                                                </TableCell>
                                            )}
                                            <TableCell>
                                                <span className="font-mono">
                                                    {it.sku}
                                                </span>{' '}
                                                {it.name}
                                            </TableCell>
                                            <TableCell>
                                                {it.base_unit}
                                            </TableCell>
                                            <TableCell className="text-right">
                                                {it.old_cost === null
                                                    ? 'baru'
                                                    : formatNumber(it.old_cost)}
                                            </TableCell>
                                            <TableCell className="text-right">
                                                {formatNumber(it.new_cost)}
                                            </TableCell>
                                            <TableCell
                                                className={`text-right ${up ? 'text-destructive' : 'text-green-700 dark:text-green-400'}`}
                                            >
                                                {it.change_pct === null
                                                    ? '-'
                                                    : `${up ? '+' : ''}${formatNumber(it.change_pct)}%`}
                                            </TableCell>
                                            <TableCell className="text-right">
                                                {it.price === null
                                                    ? '-'
                                                    : formatNumber(it.price)}
                                            </TableCell>
                                            <TableCell
                                                className={`text-right ${it.margin_pct !== null && Number(it.margin_pct) < 0 ? 'text-destructive' : ''}`}
                                            >
                                                {it.margin_pct === null
                                                    ? '-'
                                                    : `${formatNumber(it.margin_pct)}%`}
                                            </TableCell>
                                            {canSetPrices && (
                                                <TableCell>
                                                    <Input
                                                        className="text-right"
                                                        value={row.price}
                                                        onChange={(e) =>
                                                            form.setData(
                                                                'rows',
                                                                form.data.rows.map(
                                                                    (r, j) =>
                                                                        j === i
                                                                            ? {
                                                                                  ...r,
                                                                                  price: e
                                                                                      .target
                                                                                      .value,
                                                                              }
                                                                            : r,
                                                                ),
                                                            )
                                                        }
                                                        aria-label="Harga jual baru"
                                                    />
                                                    {errors[
                                                        `items.${selected.indexOf(row)}.price`
                                                    ] && (
                                                        <p className="text-xs text-destructive">
                                                            {
                                                                errors[
                                                                    `items.${selected.indexOf(row)}.price`
                                                                ]
                                                            }
                                                        </p>
                                                    )}
                                                </TableCell>
                                            )}
                                            {canSetPrices && (
                                                <TableCell className="text-right">
                                                    {row.price === ''
                                                        ? '-'
                                                        : `${marginOf(row.price, it.new_cost) ?? '-'}%`}
                                                </TableCell>
                                            )}
                                        </TableRow>
                                    );
                                })}
                            </TableBody>
                        </Table>
                        {canSetPrices && (
                            <div className="flex items-end gap-3">
                                <Field
                                    label="Berlaku mulai"
                                    htmlFor="effective_from"
                                    error={errors.effective_from}
                                >
                                    <Input
                                        id="effective_from"
                                        type="date"
                                        value={form.data.effective_from}
                                        onChange={(e) =>
                                            form.setData(
                                                'effective_from',
                                                e.target.value,
                                            )
                                        }
                                    />
                                </Field>
                                <Button
                                    type="submit"
                                    disabled={
                                        selected.length === 0 || form.processing
                                    }
                                    data-test="save-prices"
                                >
                                    Buat Harga Jual Baru ({selected.length})
                                </Button>
                            </div>
                        )}
                    </>
                )}
            </form>
        </>
    );
}

InvoicePrices.layout = {
    breadcrumbs: [
        { title: 'Pembelian', href: '/pembelian' },
        { title: 'Faktur Pembelian', href: URL },
        { title: 'Harga Beli Berubah', href: URL },
    ],
};
