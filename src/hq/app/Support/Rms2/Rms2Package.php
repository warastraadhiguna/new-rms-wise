<?php

namespace App\Support\Rms2;

use InvalidArgumentException;
use ZipArchive;

/**
 * An export package of Pos.Rms2Export (format 1): manifest.json plus one JSON file per entity, snake_case, decimals as
 * strings. Loaded whole (master data only: thousands of rows, not millions).
 */
final class Rms2Package
{
    public const FORMAT = 1;

    private const FILES = ['brands', 'categories', 'units', 'products', 'product_units', 'contacts', 'sales_reps', 'company', 'purchase_costs'];

    /**
     * @param  array<string, mixed>  $manifest
     * @param  array<string, mixed>  $data  file name (without .json) => decoded JSON
     */
    private function __construct(public readonly array $manifest, private readonly array $data, public readonly string $sha256) {}

    /** @throws InvalidArgumentException with an Indonesian message when the file is not a package */
    public static function open(string $path): self
    {
        $zip = new ZipArchive;
        if ($zip->open($path, ZipArchive::RDONLY) !== true) {
            throw new InvalidArgumentException('File bukan paket zip RMS 2.');
        }
        try {
            $manifest = self::json($zip, 'manifest');
            if (! is_array($manifest) || ($manifest['format'] ?? null) !== self::FORMAT) {
                throw new InvalidArgumentException('Format paket tidak dikenal (manifest.json format '.self::FORMAT.' dibutuhkan).');
            }
            $data = [];
            foreach (self::FILES as $name) {
                $data[$name] = self::json($zip, $name);
                if ($name !== 'company' && ! is_array($data[$name])) {
                    throw new InvalidArgumentException("Isi {$name}.json tidak valid.");
                }
            }
        } finally {
            $zip->close();
        }

        return new self($manifest, $data, (string) hash_file('sha256', $path));
    }

    /** @return list<array<string, mixed>> */
    public function rows(string $name): array
    {
        $rows = $this->data[$name] ?? [];

        return is_array($rows) ? array_values(array_filter($rows, 'is_array')) : [];
    }

    /** @return array<string, mixed>|null */
    public function company(): ?array
    {
        return is_array($this->data['company'] ?? null) ? $this->data['company'] : null;
    }

    public function exportedAt(): ?string
    {
        $value = $this->manifest['exported_at'] ?? null;

        return is_string($value) ? $value : null;
    }

    private static function json(ZipArchive $zip, string $name): mixed
    {
        $text = $zip->getFromName($name.'.json');
        if ($text === false) {
            throw new InvalidArgumentException("Paket tidak lengkap: {$name}.json tidak ada.");
        }
        try {
            return json_decode($text, true, 64, JSON_THROW_ON_ERROR);
        } catch (\JsonException) {
            throw new InvalidArgumentException("{$name}.json bukan JSON yang valid.");
        }
    }
}
