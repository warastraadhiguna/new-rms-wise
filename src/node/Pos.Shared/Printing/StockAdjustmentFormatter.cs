using System.Globalization;

namespace Pos.Shared.Printing;

/// <param name="Qty">Signed: + tambah, − kurang (entered unit).</param>
public sealed record StockAdjustmentSlipItem(string Sku, string Name, decimal Qty, string UnitCode, DateOnly? ExpiryDate);

public sealed record StockAdjustmentSlipData(
    IReadOnlyList<string> HeaderLines, string Number, DateTime AdjustedAtLocal, string LocationCode, string ReasonName, string Notes,
    string CreatedByName, string? ApprovedByName, IReadOnlyList<StockAdjustmentSlipItem> Items);

/// <summary>"Bukti Penyesuaian Stok" on the receipt printer: number, location, reason, keterangan, items with +/− qty and expiry.</summary>
public static class StockAdjustmentFormatter
{
    private const int FieldLabelWidth = 10;

    public static IReadOnlyList<string> Format(StockAdjustmentSlipData data, int width = ReceiptFormatter.Width80mm, bool reprint = false)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (width < ReceiptFormatter.MinWidth)
            throw new ArgumentOutOfRangeException(nameof(width), width, $"A receipt needs at least {ReceiptFormatter.MinWidth} characters per line.");

        var rule = new string('-', width);
        var lines = new List<string>();
        foreach (var header in data.HeaderLines)
            lines.AddRange(ReceiptFormatter.Centered(header, width));
        lines.Add(rule);
        lines.AddRange(ReceiptFormatter.Centered("BUKTI PENYESUAIAN STOK", width));
        if (reprint)
            lines.AddRange(ReceiptFormatter.Centered("CETAK ULANG", width));
        lines.Add(rule);
        lines.Add(Field("No", data.Number, width));
        lines.Add(Field("Tanggal", data.AdjustedAtLocal.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture), width));
        lines.Add(Field("Lokasi", data.LocationCode, width));
        lines.Add(Field("Alasan", data.ReasonName, width));
        lines.Add(Field("Oleh", data.CreatedByName, width));
        if (!string.IsNullOrWhiteSpace(data.ApprovedByName))
            lines.Add(Field("Disetujui", data.ApprovedByName, width));
        lines.Add(rule);
        foreach (var item in data.Items)
        {
            lines.AddRange(ReceiptFormatter.Wrap($"{item.Sku} {item.Name}", width).Take(2));
            var qty = (item.Qty > 0 ? "+" : "") + ReceiptFormatter.Number(item.Qty) + " " + item.UnitCode;
            var expiry = item.ExpiryDate is { } e ? "Exp " + e.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : "";
            var left = "  " + qty;
            lines.Add(left.Length + 1 + expiry.Length <= width ? left + expiry.PadLeft(width - left.Length) : ReceiptFormatter.Fit(left, width));
        }
        lines.Add(rule);
        lines.AddRange(ReceiptFormatter.Wrap($"Keterangan: {data.Notes}", width));
        return lines;
    }

    private static string Field(string label, string value, int width) =>
        ReceiptFormatter.Fit($"{label.PadRight(FieldLabelWidth)}: {value}", width);
}
