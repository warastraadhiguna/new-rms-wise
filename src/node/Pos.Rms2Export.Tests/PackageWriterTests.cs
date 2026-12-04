using System.IO.Compression;
using System.Text.Json;
using Pos.Rms2Export;

namespace Pos.Rms2Export.Tests;

public class PackageWriterTests
{
    [Fact]
    public void The_zip_holds_a_manifest_and_one_json_per_entity_with_decimal_strings()
    {
        var data = new Rms2Data(
            [new BrandRow(1, "Indofood", 5m)], [new CategoryRow(1, "Mie", "Rak 1")], [new UnitRow(1, "PCS", null)],
            [new ProductRow("8991002101234", "Mie goreng", 1, 1, "A1", null, true, true, true)],
            [new ProductUnitRow(7, "8991002101234", 1, 1, 1m, 3500m, true)],
            [new ContactRow("C001", true, "Budi", null, null, null, "0812", null, true, 120)],
            [new SalesRepRow(3, "Andi", null, null, "S001", true, ["8991002101234"])],
            new CompanyRow("TOKO LAMA", "Jl. A", "Jakarta", "021", null, "Terima kasih", null, 11m, true,
                new SortedDictionary<string, string> { ["1"] = "A", ["x2"] = "X" }),
            [new PurchaseCost("8991002101234", 2800m, PurchaseCosts.Weighted, 1)],
            [new ExportIssue("tStok.hargaBeli", "S9", "x")]);
        var path = Path.Combine(Path.GetTempPath(), $"rms2-{Guid.NewGuid():N}.zip");
        try
        {
            var manifest = PackageWriter.Write(path, data, "srv", "RMSV2", new DateTime(2026, 12, 4, 1, 0, 0, DateTimeKind.Utc));
            Assert.Equal(1, manifest.Counts["products"]);

            using var zip = ZipFile.OpenRead(path);
            Assert.Equal(["brands.json", "categories.json", "company.json", "contacts.json", "manifest.json", "product_units.json", "products.json",
                "purchase_costs.json", "sales_reps.json", "units.json"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
            using var units = JsonDocument.Parse(zip.GetEntry("product_units.json")!.Open());
            Assert.Equal("3500.0000", units.RootElement[0].GetProperty("price").GetString());
            Assert.Equal("8991002101234", units.RootElement[0].GetProperty("product_code").GetString());
            using var company = JsonDocument.Parse(zip.GetEntry("company.json")!.Open());
            Assert.Equal("A", company.RootElement.GetProperty("price_code").GetProperty("1").GetString());
            using var m = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
            Assert.Equal(1, m.RootElement.GetProperty("format").GetInt32());
            Assert.Equal("tStok.hargaBeli", m.RootElement.GetProperty("issues")[0].GetProperty("field").GetString());
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
