namespace Pos.Shared.Purchasing;

/// <summary>A PO line as the node knows it: what was ordered (PO unit) and what this node already received (base unit).</summary>
/// <param name="ReceivedBaseQty">Good + damaged base quantity of earlier receipts against this line.</param>
public sealed record PurchaseOrderLineState(
    Guid LineId, Guid ProductId, Guid ProductUnitId, string UnitCode, decimal Qty, decimal Conversion, decimal ReceivedBaseQty,
    bool TrackExpiry, bool AllowDecimal);

/// <summary>One entered row of "Terima Barang": quantities in the PO line's unit; one row per expiry date.</summary>
public sealed record ReceiptEntry(Guid PurchaseOrderLineId, decimal GoodQty, decimal DamagedQty, DateOnly? ExpiryDate, Guid LocationId);

/// <summary>A goods_receipt_lines row: good quantity to <c>LocationId</c>, damaged to the node's DAMAGED location.</summary>
public sealed record PlannedReceiptLine(
    int LineNo, Guid PurchaseOrderLineId, Guid ProductId, Guid ProductUnitId, Guid LocationId, DateOnly? ExpiryDate,
    decimal Qty, decimal Conversion, decimal BaseQty, decimal DamagedQty, decimal DamagedBaseQty);

/// <summary>More than the PO still expects: allowed (a warning, never a block).</summary>
public sealed record ReceiptWarning(Guid PurchaseOrderLineId, string UnitCode, decimal RemainingQty, decimal ReceivingQty, decimal ExcessQty);

public sealed record ReceiptPlan(IReadOnlyList<PlannedReceiptLine> Lines, IReadOnlyList<ReceiptWarning> Warnings);

/// <summary>A receipt that cannot be saved; <c>Code</c> is the API error code.</summary>
public sealed class GoodsReceiptException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Terima Barang against a PO: only lines of that PO (anything else is refused), quantities in the PO unit, good and
/// damaged both count as received, an expiry date for products that track expiry, whole numbers for units without
/// decimals. Receiving more than the PO still expects is a warning, not an error.
/// </summary>
public static class GoodsReceiptRules
{
    /// <summary>What the PO line still expects, in its unit (never below 0).</summary>
    public static decimal RemainingQty(PurchaseOrderLineState line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return Math.Max(0m, (line.Qty * line.Conversion - line.ReceivedBaseQty) / line.Conversion);
    }

    /// <summary>Already received, in the PO line's unit.</summary>
    public static decimal ReceivedQty(PurchaseOrderLineState line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.ReceivedBaseQty / line.Conversion;
    }

    /// <exception cref="GoodsReceiptException">
    /// <c>no_lines</c>, <c>not_in_po</c>, <c>invalid_quantity</c>, <c>expiry_required</c>.
    /// </exception>
    public static ReceiptPlan Plan(IReadOnlyList<PurchaseOrderLineState> orderLines, IReadOnlyList<ReceiptEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(orderLines);
        if (entries is not { Count: > 0 })
            throw new GoodsReceiptException("no_lines", "Isi minimal satu barang yang diterima.");

        var byId = orderLines.ToDictionary(l => l.LineId);
        var planned = new List<PlannedReceiptLine>();
        foreach (var entry in entries)
        {
            if (!byId.TryGetValue(entry.PurchaseOrderLineId, out var line))
                throw new GoodsReceiptException("not_in_po", "Barang ini tidak ada di PO.");
            if (entry.GoodQty < 0 || entry.DamagedQty < 0 || entry.GoodQty + entry.DamagedQty <= 0)
                throw new GoodsReceiptException("invalid_quantity", "Qty baik dan qty rusak tidak boleh minus dan tidak boleh keduanya 0.");
            if (!line.AllowDecimal && (entry.GoodQty != decimal.Truncate(entry.GoodQty) || entry.DamagedQty != decimal.Truncate(entry.DamagedQty)))
                throw new GoodsReceiptException("invalid_quantity", $"Qty dalam {line.UnitCode} harus bilangan bulat.");
            if (line.TrackExpiry && entry.ExpiryDate is null)
                throw new GoodsReceiptException("expiry_required", "Barang ini wajib diisi tanggal expired.");

            planned.Add(new PlannedReceiptLine(
                planned.Count + 1, line.LineId, line.ProductId, line.ProductUnitId, entry.LocationId,
                line.TrackExpiry ? entry.ExpiryDate : null,
                entry.GoodQty, line.Conversion, entry.GoodQty * line.Conversion, entry.DamagedQty, entry.DamagedQty * line.Conversion));
        }

        var warnings = planned
            .GroupBy(p => p.PurchaseOrderLineId)
            .Select(g =>
            {
                var line = byId[g.Key];
                var receiving = g.Sum(p => p.Qty + p.DamagedQty);
                var remaining = RemainingQty(line);
                return new ReceiptWarning(line.LineId, line.UnitCode, remaining, receiving, receiving - remaining);
            })
            .Where(w => w.ExcessQty > 0)
            .ToList();
        return new ReceiptPlan(planned, warnings);
    }
}
