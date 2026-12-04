import { Head, Link, router, useForm, usePage } from '@inertiajs/react';
import type { FormEvent } from 'react';
import { Field, PageHeader } from '@/components/master-data';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import {
    Table,
    TableBody,
    TableCell,
    TableHead,
    TableHeader,
    TableRow,
} from '@/components/ui/table';

type Counts = {
    create: number;
    update: number;
    unchanged: number;
    skip: number;
};

type Report = {
    dry_run: boolean;
    exported_at: string | null;
    counts: Record<string, Counts>;
    problems: { entity: string; code: string; message: string }[];
    discounts: { kind: string; code: string; name: string; pct: string }[];
    notes: string[];
};

type Run = { id: number; file_name: string; status: string; report: Report };

type RunRow = {
    id: number;
    file_name: string;
    status: string;
    created_at: string;
    imported_at: string | null;
    exported_at: string | null;
    created_by_name: string | null;
};

const URL = '/pengaturan/import-rms2';

/** Upload a package from Pos.Rms2Export, read the dry run report, then import. */
export default function ImportRms2({
    runs,
    run,
}: {
    runs: RunRow[];
    run: Run | null;
}) {
    const form = useForm<{ package: File | null }>({ package: null });
    const { errors } = usePage().props as { errors?: Record<string, string> };

    const upload = (e: FormEvent) => {
        e.preventDefault();
        form.post(URL, { forceFormData: true });
    };
    const doImport = () => {
        if (
            run &&
            window.confirm(
                `Impor ${run.file_name}? Data master pusat akan dibuat/diubah sesuai laporan dry run.`,
            )
        ) {
            router.post(
                `${URL}/${run.id}/import`,
                {},
                { preserveScroll: true },
            );
        }
    };

    return (
        <>
            <Head title="Import RMS 2" />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title="Import RMS 2"
                    description="Paket dari Pos.Rms2Export. Selalu dry run dulu: laporan menunjukkan yang akan dibuat, diubah, dilewati, dan masalah data. Impor ulang memperbarui berdasarkan kode lama, tidak menggandakan."
                />
                <Card>
                    <CardContent className="pt-6">
                        <form
                            onSubmit={upload}
                            className="flex flex-wrap items-end gap-3"
                        >
                            <Field
                                label="Paket RMS 2 (.zip)"
                                htmlFor="package"
                                error={form.errors.package}
                            >
                                <input
                                    id="package"
                                    type="file"
                                    accept=".zip"
                                    onChange={(e) =>
                                        form.setData(
                                            'package',
                                            e.target.files?.[0] ?? null,
                                        )
                                    }
                                    data-test="package-input"
                                />
                            </Field>
                            <Button
                                type="submit"
                                disabled={!form.data.package || form.processing}
                            >
                                Unggah &amp; Dry Run
                            </Button>
                        </form>
                    </CardContent>
                </Card>

                {run && (
                    <Card>
                        <CardHeader className="flex flex-row items-center justify-between">
                            <CardTitle>
                                {run.file_name}{' '}
                                <Badge
                                    variant={
                                        run.status === 'IMPORTED'
                                            ? 'default'
                                            : 'secondary'
                                    }
                                    data-test="run-status"
                                >
                                    {run.status === 'IMPORTED'
                                        ? 'Sudah diimpor'
                                        : 'Dry run'}
                                </Badge>
                            </CardTitle>
                            {run.status === 'DRY_RUN' && (
                                <Button
                                    onClick={doImport}
                                    data-test="import-button"
                                >
                                    Impor Sekarang
                                </Button>
                            )}
                        </CardHeader>
                        <CardContent className="grid gap-4 text-sm">
                            {errors?.import && (
                                <p className="text-destructive">
                                    {errors.import}
                                </p>
                            )}
                            <Table>
                                <TableHeader>
                                    <TableRow>
                                        <TableHead>Data</TableHead>
                                        <TableHead className="text-right">
                                            Baru
                                        </TableHead>
                                        <TableHead className="text-right">
                                            Diubah
                                        </TableHead>
                                        <TableHead className="text-right">
                                            Tetap
                                        </TableHead>
                                        <TableHead className="text-right">
                                            Dilewati
                                        </TableHead>
                                    </TableRow>
                                </TableHeader>
                                <TableBody>
                                    {Object.entries(run.report.counts).map(
                                        ([entity, c]) => (
                                            <TableRow
                                                key={entity}
                                                data-test="count-row"
                                            >
                                                <TableCell className="capitalize">
                                                    {entity}
                                                </TableCell>
                                                <TableCell className="text-right">
                                                    {c.create}
                                                </TableCell>
                                                <TableCell className="text-right">
                                                    {c.update}
                                                </TableCell>
                                                <TableCell className="text-right">
                                                    {c.unchanged}
                                                </TableCell>
                                                <TableCell
                                                    className={`text-right ${c.skip > 0 ? 'text-destructive' : ''}`}
                                                >
                                                    {c.skip}
                                                </TableCell>
                                            </TableRow>
                                        ),
                                    )}
                                </TableBody>
                            </Table>
                            {run.report.problems.length > 0 && (
                                <div>
                                    <h3 className="mb-1 font-semibold">
                                        Masalah data (
                                        {run.report.problems.length})
                                    </h3>
                                    <ul
                                        className="max-h-72 list-disc overflow-auto pl-5"
                                        data-test="problems"
                                    >
                                        {run.report.problems.map((p, i) => (
                                            <li key={i}>
                                                <span className="text-muted-foreground">
                                                    [{p.entity}]
                                                </span>{' '}
                                                <span className="font-mono">
                                                    {p.code}
                                                </span>
                                                : {p.message}
                                            </li>
                                        ))}
                                    </ul>
                                </div>
                            )}
                            {run.report.discounts.length > 0 && (
                                <div>
                                    <h3 className="mb-1 font-semibold">
                                        Diskon RMS 2 (tidak diimpor; buat
                                        sebagai promosi nanti)
                                    </h3>
                                    <ul
                                        className="list-disc pl-5"
                                        data-test="discounts"
                                    >
                                        {run.report.discounts.map((d, i) => (
                                            <li key={i}>
                                                {d.kind}{' '}
                                                <span className="font-mono">
                                                    {d.code}
                                                </span>{' '}
                                                {d.name}: {Number(d.pct)}%
                                            </li>
                                        ))}
                                    </ul>
                                </div>
                            )}
                            {run.report.notes.length > 0 && (
                                <ul className="list-disc pl-5 text-muted-foreground">
                                    {run.report.notes.map((n, i) => (
                                        <li key={i}>{n}</li>
                                    ))}
                                </ul>
                            )}
                        </CardContent>
                    </Card>
                )}

                {runs.length > 0 && (
                    <Table>
                        <TableHeader>
                            <TableRow>
                                <TableHead>File</TableHead>
                                <TableHead>Diunggah</TableHead>
                                <TableHead>Diekspor dari RMS 2</TableHead>
                                <TableHead>Status</TableHead>
                            </TableRow>
                        </TableHeader>
                        <TableBody>
                            {runs.map((r) => (
                                <TableRow key={r.id}>
                                    <TableCell>
                                        <Link
                                            href={`${URL}?run=${r.id}`}
                                            className="underline-offset-2 hover:underline"
                                        >
                                            {r.file_name}
                                        </Link>
                                    </TableCell>
                                    <TableCell>
                                        {r.created_at} {r.created_by_name ?? ''}
                                    </TableCell>
                                    <TableCell>
                                        {r.exported_at ?? '-'}
                                    </TableCell>
                                    <TableCell>
                                        {r.status === 'IMPORTED'
                                            ? `Diimpor ${r.imported_at ?? ''}`
                                            : 'Dry run'}
                                    </TableCell>
                                </TableRow>
                            ))}
                        </TableBody>
                    </Table>
                )}
            </div>
        </>
    );
}

ImportRms2.layout = {
    breadcrumbs: [
        { title: 'Pengaturan', href: '/pengaturan' },
        { title: 'Import RMS 2', href: URL },
    ],
};
