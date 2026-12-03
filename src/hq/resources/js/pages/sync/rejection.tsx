import { Head, useForm } from '@inertiajs/react';
import type { FormEvent } from 'react';
import { Field, PageHeader } from '@/components/master-data';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { DOC_TYPES, ResolutionBadge } from './rejections';

type Rejection = {
    id: number;
    node_code: string;
    node_name: string;
    doc_type: string;
    doc_id: string;
    row_version: number;
    outbox_id: number | null;
    doc_number: string | null;
    code: string;
    message: string;
    attempts: number;
    first_rejected_at: string;
    last_rejected_at: string;
    resolution: string | null;
    resolved_at: string | null;
    resolved_by_name: string | null;
    resolution_note: string | null;
    payload: string;
};

const URL = '/sinkron/gagal';

export default function SyncRejection({
    rejection: r,
}: {
    rejection: Rejection;
}) {
    const form = useForm({ note: '' });

    const submit = (e: FormEvent) => {
        e.preventDefault();
        form.post(`${URL}/${r.id}/resolve`, { preserveScroll: true });
    };

    return (
        <>
            <Head title={`Dokumen gagal ${r.doc_number ?? r.doc_id}`} />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title={`${DOC_TYPES[r.doc_type] ?? r.doc_type} ${r.doc_number ?? ''}`}
                    description={`${r.node_code} - ${r.node_name} · doc_id ${r.doc_id} · row_version ${r.row_version} · outbox ${r.outbox_id ?? '-'}`}
                />
                <Card>
                    <CardHeader className="flex flex-row items-center justify-between">
                        <CardTitle>Alasan penolakan</CardTitle>
                        <ResolutionBadge row={r} />
                    </CardHeader>
                    <CardContent className="grid gap-1 text-sm">
                        <span className="font-mono">{r.code}</span>
                        <span data-test="rejection-message">{r.message}</span>
                        <span className="text-muted-foreground">
                            Ditolak {r.attempts} kali, pertama{' '}
                            {r.first_rejected_at} UTC, terakhir{' '}
                            {r.last_rejected_at} UTC.
                        </span>
                        {r.resolved_at && (
                            <span className="text-muted-foreground">
                                Ditangani {r.resolved_at} UTC
                                {r.resolved_by_name
                                    ? ` oleh ${r.resolved_by_name}`
                                    : ''}
                                : {r.resolution_note}
                            </span>
                        )}
                    </CardContent>
                </Card>
                {r.resolved_at === null && (
                    <Card>
                        <CardHeader>
                            <CardTitle>Tandai sudah ditangani</CardTitle>
                        </CardHeader>
                        <CardContent>
                            <form onSubmit={submit} className="grid gap-3">
                                <Field
                                    label="Catatan (wajib): apa yang sudah dilakukan"
                                    htmlFor="note"
                                    error={form.errors.note}
                                >
                                    <textarea
                                        id="note"
                                        className="min-h-20 rounded-md border border-input bg-transparent px-3 py-2 text-sm"
                                        value={form.data.note}
                                        onChange={(e) =>
                                            form.setData('note', e.target.value)
                                        }
                                        maxLength={2000}
                                    />
                                </Field>
                                <div>
                                    <Button
                                        type="submit"
                                        disabled={form.processing}
                                        data-test="resolve-button"
                                    >
                                        Tandai sudah ditangani
                                    </Button>
                                </div>
                            </form>
                        </CardContent>
                    </Card>
                )}
                <Card>
                    <CardHeader>
                        <CardTitle>Isi dokumen (payload)</CardTitle>
                    </CardHeader>
                    <CardContent>
                        <pre
                            className="max-h-[32rem] overflow-auto rounded-md bg-muted p-3 font-mono text-xs"
                            data-test="payload"
                        >
                            {r.payload}
                        </pre>
                    </CardContent>
                </Card>
            </div>
        </>
    );
}

SyncRejection.layout = {
    breadcrumbs: [
        { title: 'Pengaturan', href: '/pengaturan' },
        { title: 'Dokumen Gagal Sinkron', href: URL },
    ],
};
