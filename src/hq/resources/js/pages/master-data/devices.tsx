import { Head, useForm } from '@inertiajs/react';
import { Ban, Check, X } from 'lucide-react';
import type { FormEvent } from 'react';
import { useState } from 'react';
import { Field, PageHeader } from '@/components/master-data';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
    Dialog,
    DialogContent,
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

type DeviceRequest = {
    id: string;
    name: string;
    type: string;
    type_text: string;
    machine_name: string | null;
    app_version: string | null;
    requested_at: string;
    device_id: string | null;
    status: string;
    status_text: string;
    notes: string | null;
    decided_by_name: string | null;
    decided_at: string | null;
};

type Props = {
    node: { id: string; code: string; name: string; type: string };
    requests: DeviceRequest[];
};

type Action = 'approve' | 'reject' | 'revoke';

const LIST = '/master-data/nodes';

const TITLES: Record<Action, string> = {
    approve: 'Setujui perangkat',
    reject: 'Tolak permintaan',
    revoke: 'Cabut perangkat',
};

function statusBadge(r: DeviceRequest) {
    switch (r.status) {
        case 'ACTIVE':
            return <Badge variant="secondary">{r.status_text}</Badge>;
        case 'PENDING':
            return <Badge>{r.status_text}</Badge>;
        default:
            return <Badge variant="destructive">{r.status_text}</Badge>;
    }
}

function DecisionDialog({
    base,
    request,
    action,
    onClose,
}: {
    base: string;
    request: DeviceRequest;
    action: Action;
    onClose: () => void;
}) {
    const form = useForm({ name: request.name, notes: '' });
    const submit = (e: FormEvent) => {
        e.preventDefault();
        const target =
            action === 'revoke'
                ? `${base}/${request.device_id}/revoke`
                : `${base}/${request.id}/${action}`;
        form.post(target, { preserveScroll: true, onSuccess: onClose });
    };
    const errors = form.errors as Record<string, string | undefined>;

    return (
        <Dialog open onOpenChange={(o) => !o && onClose()}>
            <DialogContent>
                <form onSubmit={submit} className="grid gap-4">
                    <DialogHeader>
                        <DialogTitle>{TITLES[action]}</DialogTitle>
                    </DialogHeader>
                    <p className="text-sm text-muted-foreground">
                        {request.type_text} · {request.machine_name ?? '—'} ·
                        diminta {request.requested_at}
                    </p>
                    {action === 'approve' ? (
                        <Field
                            label="Nama perangkat"
                            htmlFor="name"
                            error={form.errors.name}
                        >
                            <Input
                                id="name"
                                value={form.data.name}
                                onChange={(e) =>
                                    form.setData('name', e.target.value)
                                }
                                maxLength={100}
                                autoFocus
                            />
                        </Field>
                    ) : (
                        <Field
                            label={
                                action === 'reject'
                                    ? 'Alasan (wajib)'
                                    : 'Alasan (opsional)'
                            }
                            htmlFor="notes"
                            error={form.errors.notes}
                        >
                            <Input
                                id="notes"
                                value={form.data.notes}
                                onChange={(e) =>
                                    form.setData('notes', e.target.value)
                                }
                                maxLength={300}
                                autoFocus
                            />
                        </Field>
                    )}
                    {errors.device && (
                        <p className="text-sm text-destructive">
                            {errors.device}
                        </p>
                    )}
                    {action === 'revoke' && (
                        <p className="text-sm text-muted-foreground">
                            Node menolak perangkat ini setelah sinkron
                            berikutnya. Untuk memakainya lagi, PC harus minta
                            aktivasi ulang.
                        </p>
                    )}
                    <DialogFooter>
                        <Button
                            type="button"
                            variant="outline"
                            onClick={onClose}
                        >
                            Batal
                        </Button>
                        <Button
                            type="submit"
                            variant={
                                action === 'approve' ? 'default' : 'destructive'
                            }
                            disabled={form.processing}
                            data-test="confirm-button"
                        >
                            {TITLES[action]}
                        </Button>
                    </DialogFooter>
                </form>
            </DialogContent>
        </Dialog>
    );
}

export default function DevicesPage({ node, requests }: Props) {
    const base = `${LIST}/${node.id}/devices`;
    const [deciding, setDeciding] = useState<{
        request: DeviceRequest;
        action: Action;
    } | null>(null);

    return (
        <>
            <Head title={`${node.code} - Perangkat`} />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title={`${node.code} - Perangkat`}
                    description="Permintaan aktivasi PC kasir/admin dari node ini. Perangkat aktif setelah disetujui dan node sinkron."
                />
                <Table>
                    <TableHeader>
                        <TableRow>
                            <TableHead>Nama</TableHead>
                            <TableHead>Jenis</TableHead>
                            <TableHead>Komputer</TableHead>
                            <TableHead>Diminta</TableHead>
                            <TableHead>Status</TableHead>
                            <TableHead>Keputusan</TableHead>
                            <TableHead className="text-right">Aksi</TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {requests.map((r) => (
                            <TableRow key={r.id} data-test="device-row">
                                <TableCell>{r.name}</TableCell>
                                <TableCell>{r.type_text}</TableCell>
                                <TableCell>
                                    {r.machine_name ?? '—'}
                                    {r.app_version && (
                                        <span className="text-muted-foreground">
                                            {' '}
                                            · v{r.app_version}
                                        </span>
                                    )}
                                </TableCell>
                                <TableCell>{r.requested_at}</TableCell>
                                <TableCell>{statusBadge(r)}</TableCell>
                                <TableCell className="text-sm text-muted-foreground">
                                    {r.decided_at
                                        ? `${r.decided_by_name ?? ''} ${r.decided_at}`
                                        : '—'}
                                    {r.notes && <div>{r.notes}</div>}
                                </TableCell>
                                <TableCell className="text-right whitespace-nowrap">
                                    {r.status === 'PENDING' && (
                                        <>
                                            <Button
                                                variant="ghost"
                                                size="icon"
                                                title="Setujui"
                                                onClick={() =>
                                                    setDeciding({
                                                        request: r,
                                                        action: 'approve',
                                                    })
                                                }
                                            >
                                                <Check className="size-4" />
                                            </Button>
                                            <Button
                                                variant="ghost"
                                                size="icon"
                                                title="Tolak"
                                                onClick={() =>
                                                    setDeciding({
                                                        request: r,
                                                        action: 'reject',
                                                    })
                                                }
                                            >
                                                <X className="size-4" />
                                            </Button>
                                        </>
                                    )}
                                    {r.status === 'ACTIVE' && (
                                        <Button
                                            variant="ghost"
                                            size="icon"
                                            title="Cabut"
                                            onClick={() =>
                                                setDeciding({
                                                    request: r,
                                                    action: 'revoke',
                                                })
                                            }
                                        >
                                            <Ban className="size-4" />
                                        </Button>
                                    )}
                                </TableCell>
                            </TableRow>
                        ))}
                        {requests.length === 0 && (
                            <TableRow>
                                <TableCell
                                    colSpan={7}
                                    className="py-6 text-center text-muted-foreground"
                                >
                                    Belum ada permintaan aktivasi. Buka aplikasi
                                    kasir di PC toko (saat online) untuk
                                    mengirim permintaan.
                                </TableCell>
                            </TableRow>
                        )}
                    </TableBody>
                </Table>
            </div>
            {deciding && (
                <DecisionDialog
                    key={`${deciding.request.id}-${deciding.action}`}
                    base={base}
                    request={deciding.request}
                    action={deciding.action}
                    onClose={() => setDeciding(null)}
                />
            )}
        </>
    );
}

DevicesPage.layout = {
    breadcrumbs: [
        { title: 'Master Data', href: '/master-data' },
        { title: 'Toko & Gudang', href: LIST },
    ],
};
