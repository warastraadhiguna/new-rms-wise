using System.Globalization;

namespace Pos.Shared.Printing;

/// <param name="Location">Where the good quantity went (e.g. GUDANG); damaged goods go to the DAMAGED location.</param>
public sealed record GoodsReceiptSlipItem(
    string Sku, string Name, decimal Qty, decimal DamagedQty, string UnitCode, DateOnly? ExpiryDate, string Location);

/// <summary>Everything printed on a "Bukti Terima Barang". Times are already in the branch timezone. No prices (node).</summary>
public sealed record GoodsReceiptSlipData(
    IReadOnlyList<string> HeaderLines,
    string Number,
    DateTime ReceivedAtLocal,
    string PurchaseOrderNumber,
    string SupplierName,
    string? SupplierDocNo,
    string ReceivedByName,
    IReadOnlyList<GoodsReceiptSlipItem> Items,
    string? Notes);

/// <summary>
/// "Bukti Terima Barang" on the receipt printer: store header, receipt/PO numbers, supplier and surat jalan, each item
/// with good qty (and damaged qty), expiry and location, the totals, and signature places for the driver and receiver.
/// </summary>
public static class GoodsReceiptFormatter
{
    private const int FieldLabelWidth = 11;

    public static IReadOnlyList<string> Format(GoodsReceiptSlipData data, int width = ReceiptFormatter.Width80mm, bool reprint = false)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (width < ReceiptFormatter.MinWidth)
            throw new ArgumentOutOfRangeException(nameof(width), width, $"A receipt needs at least {ReceiptFormatter.MinWidth} characters per line.");

        var rule = new string('-', width);
        var lines = new List<string>();
        foreach (var header in data.HeaderLines)
            lines.AddRange(ReceiptFormatter.Centered(header, width));
        lines.Add(rule);
        lines.AddRange(ReceiptFormatter.Centered("BUKTI TERIMA BARANG", width));
        if (reprint)
            lines.AddRange(ReceiptFormatter.Centered("CETAK ULANG", width));
        lines.Add(rule);

        lines.Add(Field("No Terima", data.Number, width));
        lines.Add(Field("Tanggal", data.ReceivedAtLocal.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture), width));
        lines.Add(Field("No PO", data.PurchaseOrderNumber, width));
        lines.Add(Field("Supplier", data.SupplierName, width));
        if (!string.IsNullOrWhiteSpace(data.SupplierDocNo))
            lines.Add(Field("Surat Jalan", data.SupplierDocNo, width));
        lines.Add(Field("Penerima", data.ReceivedByName, width));
        lines.Add(rule);

        foreach (var item in data.Items)
        {
            lines.AddRange(ReceiptFormatter.Wrap($"{item.Sku} {item.Name}", width).Take(2));
            var detail = $"  {ReceiptFormatter.Number(item.Qty)} {item.UnitCode}";
            var where = item.Location;
            lines.Add(detail.Length + 1 + where.Length <= width ? detail + where.PadLeft(width - detail.Length) : ReceiptFormatter.Fit(detail, width));
            if (item.ExpiryDate is { } expiry)
                lines.Add("  Exp: " + expiry.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
            if (item.DamagedQty > 0)
                lines.Add(ReceiptFormatter.Fit($"  Rusak: {ReceiptFormatter.Number(item.DamagedQty)} {item.UnitCode}", width));
        }
        lines.Add(rule);
        lines.AddRange(ReceiptFormatter.Row("Jumlah baris", data.Items.Count.ToString(CultureInfo.InvariantCulture), width));
        var damaged = data.Items.Count(i => i.DamagedQty > 0);
        if (damaged > 0)
            lines.AddRange(ReceiptFormatter.Row("Ada rusak", damaged.ToString(CultureInfo.InvariantCulture) + " baris", width));
        if (!string.IsNullOrWhiteSpace(data.Notes))
            lines.AddRange(ReceiptFormatter.Wrap($"Catatan: {data.Notes}", width));
        lines.Add(rule);

        var column = width / 2;
        string Pair(string left, string right) => (Center(left, column) + Center(right, width - column)).TrimEnd();
        lines.Add("");
        lines.Add(Pair("Pengirim,", "Penerima,"));
        lines.AddRange(["", "", ""]);
        var sign = "(" + new string('_', Math.Max(4, column - 4)) + ")";
        lines.Add(Pair(sign, sign));
        return lines;
    }

    private static string Center(string text, int width)
    {
        text = ReceiptFormatter.Fit(text, width);
        var left = (width - text.Length) / 2;
        return new string(' ', left) + text + new string(' ', width - text.Length - left);
    }

    private static string Field(string label, string value, int width) =>
        ReceiptFormatter.Fit($"{label.PadRight(FieldLabelWidth)}: {value}", width);
}
