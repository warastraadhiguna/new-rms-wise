import { Head, Link } from '@inertiajs/react';
import { ClipboardList } from 'lucide-react';
import { PageHeader } from '@/components/master-data';
import {
    Card,
    CardDescription,
    CardHeader,
    CardTitle,
} from '@/components/ui/card';

const sections = [
    {
        title: 'Purchase Order (PO)',
        description:
            'Pesanan ke supplier untuk toko/gudang; PO terkirim turun ke node tujuan.',
        href: '/pembelian/po',
        icon: ClipboardList,
    },
];

export default function PurchasingIndex() {
    return (
        <>
            <Head title="Pembelian" />
            <div className="flex flex-col gap-4 p-4">
                <PageHeader
                    title="Pembelian"
                    description="Semua pembelian lewat pusat: PO, penerimaan dari node, faktur, dan hutang."
                />
                <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
                    {sections.map((s) => (
                        <Link key={s.href} href={s.href} prefetch>
                            <Card className="h-full transition-colors hover:bg-muted/40">
                                <CardHeader>
                                    <s.icon className="size-5 text-muted-foreground" />
                                    <CardTitle>{s.title}</CardTitle>
                                    <CardDescription>
                                        {s.description}
                                    </CardDescription>
                                </CardHeader>
                            </Card>
                        </Link>
                    ))}
                </div>
            </div>
        </>
    );
}

PurchasingIndex.layout = {
    breadcrumbs: [{ title: 'Pembelian', href: '/pembelian' }],
};
