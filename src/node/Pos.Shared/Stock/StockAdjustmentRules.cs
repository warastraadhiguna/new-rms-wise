namespace Pos.Shared.Stock;

/// <summary>An entered Penyesuaian Stok line: signed quantity (+ tambah, − kurang) in the chosen unit.</summary>
public sealed record AdjustmentEntry(Guid ProductId, string Name, string UnitCode, decimal Qty, decimal Conversion, bool AllowDecimal, bool TrackExpiry,
    DateOnly? ExpiryDate);

/// <summary>
/// Penyesuaian Stok manual rules (no database): keterangan required, quantities not 0 (whole numbers for whole units),
/// an expiry date for products that track it, base qty = qty × conversion (sign kept). Lines beyond the limit of setting
/// stock.adjust_approval_qty (absolute base qty; 0 = no limit) need a supervisor's password.
/// </summary>
public static class StockAdjustmentRules
{
    /// <exception cref="StockCountException"><c>notes_required</c>, <c>no_lines</c>, <c>invalid_quantity</c>, <c>expiry_required</c>.</exception>
    public static IReadOnlyList<decimal> Validate(string? notes, IReadOnlyList<AdjustmentEntry> lines)
    {
        if (string.IsNullOrWhiteSpace(notes))
            throw new StockCountException("notes_required", "Keterangan wajib diisi.");
        if (lines is not { Count: > 0 })
            throw new StockCountException("no_lines", "Isi minimal satu barang.");
        return lines.Select(l =>
        {
            if (l.Qty == 0)
                throw new StockCountException("invalid_quantity", $"{l.Name}: qty tidak boleh 0.");
            if (!l.AllowDecimal && l.Qty != decimal.Truncate(l.Qty))
                throw new StockCountException("invalid_quantity", $"{l.Name}: qty dalam {l.UnitCode} harus bilangan bulat.");
            if (l.TrackExpiry && l.ExpiryDate is null)
                throw new StockCountException("expiry_required", $"{l.Name}: tanggal expired wajib diisi.");
            return l.Qty * l.Conversion;
        }).ToList();
    }

    /// <summary>True when any line's absolute base quantity is above the limit (limit 0 or less = never).</summary>
    public static bool NeedsApproval(IEnumerable<decimal> baseQuantities, decimal limit) =>
        limit > 0 && baseQuantities.Any(q => Math.Abs(q) > limit);
}
