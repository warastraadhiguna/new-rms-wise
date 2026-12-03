using Pos.Shared.Printing;

namespace Pos.Tests.Printing;

public class StockAdjustmentFormatterTests
{
    private static StockAdjustmentSlipData Slip() => new(
        ["TOKO DEV"], "TK01-PS-202612-000002", new DateTime(2026, 12, 4, 10, 5, 0), "DISPLAY", "Barang rusak", "Kemasan bocor dimakan tikus",
        "Admin Toko", "Supervisor", [
            new StockAdjustmentSlipItem("SKU1", "Teh kotak 200ml rasa melati yang panjang sekali namanya", -12m, "PCS", new DateOnly(2027, 1, 31)),
            new StockAdjustmentSlipItem("SKU2", "Gula", 2.5m, "KG", null),
        ]);

    [Theory]
    [InlineData(ReceiptFormatter.Width80mm)]
    [InlineData(ReceiptFormatter.Width58mm)]
    public void No_line_is_wider_than_the_paper(int width) =>
        Assert.All(StockAdjustmentFormatter.Format(Slip(), width), l => Assert.True(l.Length <= width, $"'{l}' > {width}"));

    [Fact]
    public void Shows_number_reason_signed_quantities_expiry_and_keterangan()
    {
        var lines = StockAdjustmentFormatter.Format(Slip(), reprint: true);
        Assert.Contains(lines, l => l.Trim() == "BUKTI PENYESUAIAN STOK");
        Assert.Contains(lines, l => l.Trim() == "CETAK ULANG");
        Assert.Contains("No        : TK01-PS-202612-000002", lines);
        Assert.Contains("Alasan    : Barang rusak", lines);
        Assert.Contains("Disetujui : Supervisor", lines);
        Assert.Contains(lines, l => l.StartsWith("  -12 PCS", StringComparison.Ordinal) && l.EndsWith("Exp 31/01/2027", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("  +2,5 KG", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Keterangan: Kemasan bocor", StringComparison.Ordinal));
    }
}
