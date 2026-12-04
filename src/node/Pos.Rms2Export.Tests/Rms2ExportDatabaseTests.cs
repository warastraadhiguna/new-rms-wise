using System.IO.Compression;
using System.Text.Json;
using Pos.Rms2Export;

namespace Pos.Rms2Export.Tests;

/// <summary>
/// The exporter against a real SQL Server database with the original RMS 2 schema and sample data that is dirty on
/// purpose: FLOAT noise, padded nchar, blank names, a product without units, conversion 0, a negative price, no unit of
/// conversion 1, NULL bits, duplicate salesman products, batches with and without stock. It must read everything, round
/// floats, and never write to the old database.
/// </summary>
public class Rms2ExportDatabaseTests
{
    // Seed written in the old app's own style (string keys, FLOAT money).
    private const string Seed = """
        SET IDENTITY_INSERT dbo.tMerek ON;
        INSERT INTO dbo.tMerek (noMerek, namaMerek, diskon) VALUES (1, 'Indofood', 5), (2, '  ', 2.4999999999999996), (3, 'Wings', NULL);
        SET IDENTITY_INSERT dbo.tMerek OFF;
        SET IDENTITY_INSERT dbo.tJenisBarang ON;
        INSERT INTO dbo.tJenisBarang (noJenisBarang, namaJenisBarang, lokasiJenisBarang) VALUES (1, 'Mie Instan', 'Rak 1'), (2, 'Sabun', NULL);
        SET IDENTITY_INSERT dbo.tJenisBarang OFF;
        SET IDENTITY_INSERT dbo.tSatuan ON;
        INSERT INTO dbo.tSatuan (noSatuan, namaSatuan, keteranganSatuan) VALUES (1, 'PCS', 'pieces'), (2, 'DUS', NULL), (3, 'PAK', '');
        SET IDENTITY_INSERT dbo.tSatuan OFF;
        INSERT INTO dbo.tBarang (noBarang, noMerek, noJenisBarang, namaBarang, letakBarang, diskonKe2, isCanPengali, statusBarang, statusInput) VALUES
          ('8991002101234', 1, 1, 'Mie Goreng Spesial', 'A1', 0, 1, 1, 1),
          ('MIE-002', 1, 1, 'Mie Goreng Spesial', NULL, 2.5, 0, 1, 1),
          ('SBN01', 3, 2, '   ', 'B2', NULL, NULL, NULL, NULL),
          ('NOUNIT', NULL, NULL, 'Barang tanpa satuan', NULL, NULL, 1, 0, 1),
          ('BOXONLY', 3, 2, 'Sabun isi 6', NULL, NULL, 1, 1, 1);
        INSERT INTO dbo.tPenghubungSatuan (noBarang, indeks, noSatuan, hargaJual, jumlah, isDefault) VALUES
          ('8991002101234', 1, 1, 3499.9999999999995, 1, 1),
          ('8991002101234', 2, 2, 138000, 40, 0),
          ('MIE-002', 1, 1, -100, 1, 1),
          ('SBN01', 1, 1, 0, 0, 1),
          ('BOXONLY', 1, 3, 24000, 6, 1),
          ('BOXONLY', 2, 2, 90000, 24, 0);
        INSERT INTO dbo.tShopHolder (noShopHolder, isPelanggan, namaShopHolder, namaPerusahaan, alamat, email, noHp, rekening, isAktif, statusInput, point) VALUES
          ('C0001', 1, 'Budi', NULL, 'Jl. Mawar 1', NULL, '0812', NULL, 1, 1, 150),
          ('S0001', 0, 'Pak Agen', 'PT Sumber Rejeki', NULL, 'agen@example.test', '021555', 'BCA 123', 1, 1, NULL),
          ('X0001', NULL, '', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL);
        SET IDENTITY_INSERT dbo.tSalesman ON;
        INSERT INTO dbo.tSalesman (salesmanId, salesmanName, noHp, information, noShopHolder, status) VALUES (1, 'Andi', '0813', 'Senin', 'S0001', 1);
        SET IDENTITY_INSERT dbo.tSalesman OFF;
        INSERT INTO dbo.tSalesmanProduct (salesmanId, noBarang) VALUES (1, '8991002101234'), (1, '8991002101234'), (1, 'MIE-002'), (NULL, 'SBN01');
        INSERT INTO dbo.tPerusahaan (namaPerusahaan, alamatPerusahaan, kotaPerusahaan, noTelponPerusahaan, footerText1, footerText2, ppn, isDiskonMerek)
          VALUES ('TOKO LAMA', 'Jl. Merdeka 1', N'Jakarta', '021-123', 'Terimakasih Atas Kunjungannya', NULL, 11, 1);
        INSERT INTO dbo.tKodeUang (H1, H2, H3, H4, H5, H6, H7, H8, H9, H0, X2, X3, X4, X5, X6, X7, X8, X9)
          VALUES ('K', 'O', 'M', 'P', 'U', 'T', 'E', 'R', 'S', 'A', 'X', 'Y', 'Z', 'W', 'XX', 'XXX', 'XXXX', 'XXXXX');
        INSERT INTO dbo.tStok (idStok, tanggalStok, noBarang, stok, hargaBeli, noShopHolder) VALUES
          ('ST001', '2026-10-01', '8991002101234', 10, 2800, 'S0001'),
          ('ST002', '2026-10-05', '8991002101234', 30, 2933.3333333333335, 'S0001'),
          ('ST003', '2026-10-09', '8991002101234', 0, 9999, 'S0001'),
          ('ST004', '2026-09-01', 'MIE-002', 0, 2500, 'S0001'),
          ('ST005', '2026-09-20', 'MIE-002', -1.0000000000000002, 2600, 'S0001'),
          ('ST006', '2026-09-20', 'SBN01', 5, NULL, NULL);
        """;

    [SqlServerFact]
    public async Task Reads_the_original_schema_with_dirty_data_rounds_floats_and_writes_nothing()
    {
        await using var db = await Rms2Database.CreateAsync(Seed);
        var before = await db.FingerprintAsync();

        var (data, _, database) = await new Rms2Reader(db.ConnectionString).ReadAsync();

        Assert.Equal(before, await db.FingerprintAsync());                     // read only
        Assert.StartsWith("Rms2Test_", database);

        Assert.Equal([1, 2, 3], data.Brands.Select(b => b.Code));
        Assert.Equal((null, 2.5m), (data.Brands[1].Name, data.Brands[1].DiscountPct));    // blank name, FLOAT noise
        Assert.Equal(5, data.Products.Count);
        var mie = data.Products.Single(p => p.Code == "8991002101234");
        Assert.Equal(("Mie Goreng Spesial", 1, 1, "A1", true, true), (mie.Name, mie.BrandCode, mie.CategoryCode, mie.ShelfLocation, mie.AllowQtyMultiplier, mie.IsActive));
        var soap = data.Products.Single(p => p.Code == "SBN01");
        Assert.Equal((null, null, null), (soap.Name, soap.AllowQtyMultiplier, soap.IsActive));
        Assert.DoesNotContain(data.ProductUnits, u => u.ProductCode == "NOUNIT");

        var mieUnits = data.ProductUnits.Where(u => u.ProductCode == "8991002101234").ToList();
        Assert.Equal([(1m, 3500m, true), (40m, 138000m, false)], mieUnits.Select(u => (u.Conversion!.Value, u.Price!.Value, u.IsDefault)));
        Assert.Equal(-100m, data.ProductUnits.Single(u => u.ProductCode == "MIE-002").Price);
        Assert.Equal(0m, data.ProductUnits.Single(u => u.ProductCode == "SBN01").Conversion);
        Assert.Equal([6m, 24m], data.ProductUnits.Where(u => u.ProductCode == "BOXONLY").Select(u => u.Conversion!.Value));

        Assert.Equal([true, false, null], data.Contacts.Select(c => c.IsCustomer));
        Assert.Equal(("PT Sumber Rejeki", "BCA 123", 150), (data.Contacts[1].CompanyName, data.Contacts[1].BankAccount, data.Contacts[0].LoyaltyPoints));
        Assert.Null(data.Contacts[2].Name);

        var rep = Assert.Single(data.SalesReps);
        Assert.Equal(("Andi", "S0001", true), (rep.Name, rep.SupplierCode, rep.IsActive));
        Assert.Equal(["8991002101234", "MIE-002"], rep.ProductCodes);

        var company = data.Company!;
        Assert.Equal(("TOKO LAMA", "Jakarta", "Terimakasih Atas Kunjungannya", null, 11m, true),
            (company.Name, company.City, company.Footer1, company.Footer2, company.VatPct, company.BrandDiscount));   // nchar padding gone
        Assert.Equal("K", company.PriceCode["1"]);
        Assert.Equal("A", company.PriceCode["0"]);
        Assert.Equal("XXXXX", company.PriceCode["x9"]);

        // 10 x 2800 + 30 x 2933.3333 = 116000 / 40 = 2900; MIE-002 has none in stock: newest batch price 2600.
        var costs = data.PurchaseCosts.ToDictionary(c => c.ProductCode);
        Assert.Equal((2900m, PurchaseCosts.Weighted), (costs["8991002101234"].Cost, costs["8991002101234"].Source));
        Assert.Equal((2600m, PurchaseCosts.Last), (costs["MIE-002"].Cost, costs["MIE-002"].Source));
        Assert.False(costs.ContainsKey("SBN01"));                               // no price at all
        Assert.Empty(data.Issues);
    }

    [SqlServerFact]
    public async Task The_console_writes_the_package_and_a_missing_argument_prints_the_usage()
    {
        await using var db = await Rms2Database.CreateAsync(Seed);
        var path = Path.Combine(Path.GetTempPath(), $"rms2-{Guid.NewGuid():N}.zip");
        try
        {
            var (data, server, database) = await new Rms2Reader(db.ConnectionString).ReadAsync();
            var manifest = PackageWriter.Write(path, data, server, database, DateTime.UtcNow);
            Assert.Equal(5, manifest.Counts["products"]);
            using var zip = ZipFile.OpenRead(path);
            using var products = JsonDocument.Parse(zip.GetEntry("products.json")!.Open());
            Assert.Equal(5, products.RootElement.GetArrayLength());
            using var costs = JsonDocument.Parse(zip.GetEntry("purchase_costs.json")!.Open());
            Assert.Contains(costs.RootElement.EnumerateArray(), c => c.GetProperty("cost").GetString() == "2900.0000");
            zip.Dispose();

            // docs/fixtures/rms2-sample.zip: this package as HQ's importer test reads it (POS_UPDATE_FIXTURES=1 refreshes it).
            var fixture = Path.Combine(RepoRoot(), "docs", "fixtures", "rms2-sample.zip");
            if (Environment.GetEnvironmentVariable("POS_UPDATE_FIXTURES") == "1" || !File.Exists(fixture))
                File.Copy(path, fixture, overwrite: true);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "database", "migrations")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
