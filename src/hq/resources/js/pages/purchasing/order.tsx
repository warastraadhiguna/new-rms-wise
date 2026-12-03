import { Head, Link, router, useForm, usePage } from '@inertiajs/react';
import { FileText, Pencil, Send } from 'lucide-react';
import type { FormEvent } from 'react';
import { useState } from 'react';
import { Field, formatNumber, PageHeader } from '@/components/master-data';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import {
    Dialog,
    DialogContent,
    DialogDescription,
    DialogFooter,
    DialogHeader,
    DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import {
    Table,
    TableBody,
    TableCell,
    TableHead,
    TableHeader,
    TableRow,
} from '@/components/ui/table';
import type { ReceiveState } from './orders';
import { RECEIVE_LABELS, StatusBadge } from './orders';

type Order = {
    id: string;
    number: string;
    status: string;
    order_date: string;
    expected_date: string | null;
    notes: string | null;
    sent_at: string | null;
    closed_at: string | null;
    close_reason: string | null;
    created_at: string;
    supplier_name: string;
    sales_rep_name: string | null;
    node_code: string;
    node_name: string;
    created_by_name: string | null;
    sent_by_name: string | null;
    closed_by_name: string | null;
    receive_state: ReceiveState;
};

type Line = {
    id: string;
    line_no: number;
    sku: string;
    name: string;
    unit_code: string;
    qty: string;
    unit_price: string;
    amount: string;
    received_qty: string;
    remaining_qty: string;
    excess_qty: string;
    damaged_qty: string;
};

type Receipt = {
    id: string;
    number: string;
    received_at: string;
    supplier_doc_no: string | null;
    node_code: string;
    created_by_name: string | null;
};

type Props = {
    order: Order;
    lines: Line[];
    receipts: Receipt[];
    statuses: Record<string, string>;
    canEdit: boolean;
};

const URL = '/pembelian/po';

function ReasonDialog({
    open,
    onOpenChange,
    title,
    description,
    url,
    required,
    action,
}: {
    open: boolean;
    onOpenChange: (open: boolean) => void;
    title: string;
    description: string;
    url: string;
    required: boolean;
    action: string;
}) {
    const form = useForm({ reason: '' });
    const submit = (e: FormEvent) => {
        e.preventDefault();
        form.post(url, {
            preserveScroll: true,
            onSuccess: () => onOpenChange(false),
        });
    };
    const errors = form.errors as Record<string, string>;
    return (
        <Dialog open={open} onOpenChange={onOpenChange}>
            <DialogContent>
                <form onSubmit={submit} className="grid gap-3">
                    <DialogHeader>
                        <DialogTitle>{title}</DialogTitle>
                        <DialogDescription>{description}</DialogDescription>
                    </DialogHeader>
                    <Field
                        label={required ? 'Alasan (wajib)' : 'Alasan'}
                        htmlFor="reason"
                        error={errors.reason ?? errors.status}
                    >
                        <Input
                            id="reason"
                            value={form.data.reason}
                            onChange={(e) =>
                                form.setData('reason', e.target.value)
                            }
                            maxLength={300}
                            data-test="reason-input"
                        />
                    </Field>
                    <DialogFooter>
                        <Button
                            type="button"
                            variant="outline"
                            onClick={() => onOpenChange(false)}
                        >
                            Kembali
                        </Button>
                        <Button
                            type="submit"
                            variant="destructive"
                            disabled={form.processing}
                            data-test="reason-submit"
                        >
                            {action}
                        </Button>
                    </DialogFooter>
                </form>
            </DialogContent>
        </Dialog>
    );
}

export default function PurchaseOrderShow({
    order,
    lines,
    receipts,
    statuses,
    canEdit,
}: Props) {
    const { errors } = usePage().props as { errors?: Record<string, string> };
    const [closing, setClosing] = useState(false);
    const [cancelling, setCancelling] = useState(false);
    const total = lines.reduce((s, l) => s + Number(l.amount), 0);

    const send = () => {
        if (
            window.confirm(
                `Kirim ${order.number} ke ${order.node_code}? Setelah dikirim PO tidak bisa diubah.`,
            )
        ) {
            router.post(
                `${URL}/${order.id}/send`,
                {},
                { preserveScroll: true },
            );
        }
    };

    return (
        <>
            <Head title={order.number} />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title={`PO ${order.number}`}
                    description={`${order.supplier_name} → ${order.node_code} - ${order.node_name}`}
                    actions={
                        <>
                            {order.status !== 'CANCELLED' && (
                                <Button variant="outline" asChild>
                                    <a
                                        href={`${URL}/${order.id}/pdf`}
                                        target="_blank"
                                        rel="noreferrer"
                                    >
                                        <FileText className="size-4" /> Cetak PO
                                    </a>
                                </Button>
                            )}
                            {canEdit && order.status === 'DRAFT' && (
                                <>
                                    <Button variant="outline" asChild>
                                        <Link href={`${URL}/${order.id}/edit`}>
                                            <Pencil className="size-4" /> Ubah
                                        </Link>
                                    </Button>
                                    <Button onClick={send} data-test="send-po">
                                        <Send className="size-4" /> Kirim ke
                                        Node
                                    </Button>
                                </>
                            )}
                            {canEdit && order.status === 'SENT' && (
                                <Button
                                    variant="secondary"
                                    onClick={() => setClosing(true)}
                                    data-test="close-po"
                                >
                                    Tutup PO
                                </Button>
                            )}
                            {canEdit &&
                                (order.status === 'DRAFT' ||
                                    order.status === 'SENT') && (
                                    <Button
                                        variant="destructive"
                                        onClick={() => setCancelling(true)}
                                        data-test="cancel-po"
                                    >
                                        Batalkan
                                    </Button>
                                )}
                        </>
                    }
                />
                {errors?.status && !closing && !cancelling && (
                    <p
                        className="text-sm text-destructive"
                        data-test="po-error"
                    >
                        {errors.status}
                    </p>
                )}
                <Card>
                    <CardContent className="grid gap-x-6 gap-y-1 pt-6 text-sm sm:grid-cols-3">
                        <div>
                            Status:{' '}
                            <StatusBadge
                                status={order.status}
                                statuses={statuses}
                            />
                        </div>
                        <div>Tanggal PO: {order.order_date}</div>
                        <div>Perkiraan tiba: {order.expected_date ?? '-'}</div>
                        <div>Salesman: {order.sales_rep_name ?? '-'}</div>
                        <div>
                            Penerimaan:{' '}
                            <span data-test="receive-state">
                                {order.status === 'DRAFT'
                                    ? '-'
                                    : RECEIVE_LABELS[order.receive_state]}
                            </span>
                        </div>
                        <div>
                            Dibuat: {order.created_at}{' '}
                            {order.created_by_name ?? ''}
                        </div>
                        {order.sent_at && (
                            <div>
                                Dikirim: {order.sent_at}{' '}
                                {order.sent_by_name ?? ''}
                            </div>
                        )}
                        {order.closed_at && (
                            <div className="sm:col-span-2">
                                {order.status === 'CANCELLED'
                                    ? 'Dibatalkan'
                                    : 'Ditutup'}
                                : {order.closed_at} {order.closed_by_name ?? ''}
                                {order.close_reason
                                    ? ` — ${order.close_reason}`
                                    : ''}
                            </div>
                        )}
                        {order.notes && (
                            <div className="sm:col-span-3">
                                Catatan: {order.notes}
                            </div>
                        )}
                    </CardContent>
                </Card>
                <Table>
                    <TableHeader>
                        <TableRow>
                            <TableHead className="w-10">No</TableHead>
                            <TableHead>Barang</TableHead>
                            <TableHead>Satuan</TableHead>
                            <TableHead className="text-right">
                                Dipesan
                            </TableHead>
                            <TableHead className="text-right">
                                Diterima
                            </TableHead>
                            <TableHead className="text-right">
                                (rusak)
                            </TableHead>
                            <TableHead className="text-right">Sisa</TableHead>
                            <TableHead className="text-right">Lebih</TableHead>
                            <TableHead className="text-right">Harga</TableHead>
                            <TableHead className="text-right">Jumlah</TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {lines.map((l) => (
                            <TableRow key={l.id} data-test="po-line">
                                <TableCell>{l.line_no}</TableCell>
                                <TableCell>
                                    <span className="font-mono">{l.sku}</span>{' '}
                                    {l.name}
                                </TableCell>
                                <TableCell>{l.unit_code}</TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(l.qty)}
                                </TableCell>
                                <TableCell
                                    className="text-right"
                                    data-test="received-qty"
                                >
                                    {formatNumber(l.received_qty)}
                                </TableCell>
                                <TableCell className="text-right text-muted-foreground">
                                    {Number(l.damaged_qty) > 0
                                        ? formatNumber(l.damaged_qty)
                                        : ''}
                                </TableCell>
                                <TableCell
                                    className="text-right font-medium"
                                    data-test="remaining-qty"
                                >
                                    {formatNumber(l.remaining_qty)}
                                </TableCell>
                                <TableCell className="text-right text-amber-600">
                                    {Number(l.excess_qty) > 0
                                        ? formatNumber(l.excess_qty)
                                        : ''}
                                </TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(l.unit_price)}
                                </TableCell>
                                <TableCell className="text-right">
                                    {formatNumber(l.amount)}
                                </TableCell>
                            </TableRow>
                        ))}
                        <TableRow>
                            <TableCell
                                colSpan={9}
                                className="text-right font-medium"
                            >
                                Total
                            </TableCell>
                            <TableCell className="text-right font-medium">
                                {formatNumber(total)}
                            </TableCell>
                        </TableRow>
                    </TableBody>
                </Table>
                <Card>
                    <CardHeader>
                        <CardTitle>Penerimaan barang dari node</CardTitle>
                    </CardHeader>
                    <CardContent>
                        {receipts.length === 0 ? (
                            <p className="text-sm text-muted-foreground">
                                Belum ada penerimaan yang masuk lewat sinkron.
                            </p>
                        ) : (
                            <Table>
                                <TableHeader>
                                    <TableRow>
                                        <TableHead>No Terima</TableHead>
                                        <TableHead>Waktu</TableHead>
                                        <TableHead>Node</TableHead>
                                        <TableHead>No Surat Jalan</TableHead>
                                        <TableHead>Oleh</TableHead>
                                    </TableRow>
                                </TableHeader>
                                <TableBody>
                                    {receipts.map((r) => (
                                        <TableRow
                                            key={r.id}
                                            data-test="receipt-row"
                                        >
                                            <TableCell className="font-mono">
                                                {r.number}
                                            </TableCell>
                                            <TableCell>
                                                {r.received_at}
                                            </TableCell>
                                            <TableCell>{r.node_code}</TableCell>
                                            <TableCell>
                                                {r.supplier_doc_no ?? '-'}
                                            </TableCell>
                                            <TableCell>
                                                {r.created_by_name ?? ''}
                                            </TableCell>
                                        </TableRow>
                                    ))}
                                </TableBody>
                            </Table>
                        )}
                    </CardContent>
                </Card>
            </div>
            <ReasonDialog
                open={closing}
                onOpenChange={setClosing}
                title="Tutup PO"
                description="PO yang ditutup tidak bisa diterima lagi di node. Alasan wajib bila belum diterima lengkap."
                url={`${URL}/${order.id}/close`}
                required={order.receive_state !== 'COMPLETE'}
                action="Tutup PO"
            />
            <ReasonDialog
                open={cancelling}
                onOpenChange={setCancelling}
                title="Batalkan PO"
                description="Hanya PO yang belum ada penerimaannya yang bisa dibatalkan."
                url={`${URL}/${order.id}/cancel`}
                required
                action="Batalkan PO"
            />
        </>
    );
}

PurchaseOrderShow.layout = {
    breadcrumbs: [
        { title: 'Pembelian', href: '/pembelian' },
        { title: 'Purchase Order', href: URL },
        { title: 'Detail PO', href: URL },
    ],
};
