using Pos.Shared.Printing;

namespace Pos.Tests.Printing;

public class GoodsReceiptFormatterTests
{
    private static GoodsReceiptSlipData Slip(string? docNo = "SJ-7781") => new(
        ["GUDANG DEV", "Jl. Merdeka No. 1"],
        "GD01-TB-202612-000003",
        new DateTime(2026, 12, 3, 9, 15, 0),
        "HQ-PO-202612-000010",
        "PT Sumber Makmur Sentosa Jaya Abadi",
        docNo,
        "Staf Gudang",
        [
            new GoodsReceiptSlipItem("SKU001", "Susu UHT coklat 200ml karton isi 24 kotak", 5m, 1m, "KRT", new DateOnly(2027, 3, 31), "STORAGE"),
            new GoodsReceiptSlipItem("SKU002", "Gula pasir", 12.5m, 0m, "KG", null, "STORAGE"),
        ],
        "kardus penyok 1");

    [Theory]
    [InlineData(ReceiptFormatter.Width80mm)]
    [InlineData(ReceiptFormatter.Width58mm)]
    public void No_line_is_wider_than_the_paper(int width)
    {
        Assert.All(GoodsReceiptFormatter.Format(Slip(), width), l => Assert.True(l.Length <= width, $"'{l}' > {width}"));
    }

    [Fact]
    public void Shows_numbers_supplier_items_expiry_damaged_and_signatures()
    {
        var lines = GoodsReceiptFormatter.Format(Slip());

        Assert.Equal("GUDANG DEV", lines[0].Trim());
        Assert.Contains(lines, l => l.Trim() == "BUKTI TERIMA BARANG");
        Assert.Contains("No Terima  : GD01-TB-202612-000003", lines);
        Assert.Contains("Tanggal    : 03/12/2026 09:15", lines);
        Assert.Contains("No PO      : HQ-PO-202612-000010", lines);
        Assert.Contains("Surat Jalan: SJ-7781", lines);
        Assert.Contains(lines, l => l.StartsWith("  5 KRT", StringComparison.Ordinal) && l.EndsWith("STORAGE", StringComparison.Ordinal));
        Assert.Contains("  Exp: 31/03/2027", lines);
        Assert.Contains("  Rusak: 1 KRT", lines);
        Assert.Contains(lines, l => l.StartsWith("  12,5 KG", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Catatan: kardus penyok 1", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Pengirim,", StringComparison.Ordinal) && l.Contains("Penerima,", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("Rp", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_surat_jalan_the_line_is_left_out_and_a_reprint_says_so()
    {
        var lines = GoodsReceiptFormatter.Format(Slip(docNo: null), reprint: true);
        Assert.DoesNotContain(lines, l => l.StartsWith("Surat Jalan", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Trim() == "CETAK ULANG");
    }
}
