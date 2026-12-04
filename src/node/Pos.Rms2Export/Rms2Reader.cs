using System.Data;
using Microsoft.Data.SqlClient;

namespace Pos.Rms2Export;

/// <summary>
/// Reads the RMS 2 master data (schema docs/rms2/schema.sql). READ ONLY: every statement is a SELECT, run inside a
/// transaction that is always rolled back, on a connection opened with ApplicationIntent=ReadOnly — nothing in the old
/// database is ever written. FLOAT columns go through <see cref="Rms2Values.Round4"/>; unusable ones are reported.
/// </summary>
public sealed class Rms2Reader(string connectionString)
{
    private readonly List<ExportIssue> _issues = [];

    public static string ReadOnly(string connectionString) =>
        new SqlConnectionStringBuilder(connectionString) { ApplicationIntent = ApplicationIntent.ReadOnly }.ConnectionString;

    public async Task<(Rms2Data Data, string Server, string Database)> ReadAsync(CancellationToken ct = default)
    {
        await using var c = new SqlConnection(ReadOnly(connectionString));
        await c.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            var brands = await RowsAsync(c, tx, "SELECT noMerek, namaMerek, diskon FROM dbo.tMerek ORDER BY noMerek",
                r => new BrandRow(r.GetInt32(0), Str(r, 1), Num(r, 2, "tMerek.diskon", r.GetInt32(0).ToString())), ct);
            var categories = await RowsAsync(c, tx, "SELECT noJenisBarang, namaJenisBarang, lokasiJenisBarang FROM dbo.tJenisBarang ORDER BY noJenisBarang",
                r => new CategoryRow(r.GetInt32(0), Str(r, 1), Str(r, 2)), ct);
            var units = await RowsAsync(c, tx, "SELECT noSatuan, namaSatuan, keteranganSatuan FROM dbo.tSatuan ORDER BY noSatuan",
                r => new UnitRow(r.GetInt32(0), Str(r, 1), Str(r, 2)), ct);
            var products = await RowsAsync(c, tx,
                """
                SELECT noBarang, namaBarang, noMerek, noJenisBarang, letakBarang, diskonKe2, isCanPengali, statusBarang, statusInput
                FROM dbo.tBarang ORDER BY noBarang
                """,
                r => new ProductRow(r.GetString(0).Trim(), Str(r, 1), Int(r, 2), Int(r, 3), Str(r, 4),
                    Num(r, 5, "tBarang.diskonKe2", r.GetString(0)), Bit(r, 6), Bit(r, 7), Bit(r, 8)), ct);
            var productUnits = await RowsAsync(c, tx,
                "SELECT noPenghubungSatuan, noBarang, noSatuan, indeks, jumlah, hargaJual, isDefault FROM dbo.tPenghubungSatuan ORDER BY noPenghubungSatuan",
                r => new ProductUnitRow(r.GetInt32(0), Str(r, 1), Int(r, 2), r.IsDBNull(3) ? null : r.GetInt16(3),
                    Num(r, 4, "tPenghubungSatuan.jumlah", r.GetInt32(0).ToString()), Num(r, 5, "tPenghubungSatuan.hargaJual", r.GetInt32(0).ToString()),
                    r.GetBoolean(6)), ct);
            var contacts = await RowsAsync(c, tx,
                """
                SELECT noShopHolder, isPelanggan, namaShopHolder, namaPerusahaan, alamat, email, noHp, rekening, isAktif, point
                FROM dbo.tShopHolder ORDER BY noShopHolder
                """,
                r => new ContactRow(r.GetString(0).Trim(), Bit(r, 1), Str(r, 2), Str(r, 3), Str(r, 4), Str(r, 5), Str(r, 6), Str(r, 7), Bit(r, 8), Int(r, 9)), ct);
            var repProducts = (await RowsAsync(c, tx, "SELECT salesmanId, noBarang FROM dbo.tSalesmanProduct WHERE salesmanId IS NOT NULL AND noBarang IS NOT NULL",
                r => (Id: r.GetInt32(0), Product: r.GetString(1).Trim()), ct)).ToLookup(p => p.Id, p => p.Product);
            var reps = await RowsAsync(c, tx, "SELECT salesmanId, salesmanName, noHp, information, noShopHolder, status FROM dbo.tSalesman ORDER BY salesmanId",
                r => new SalesRepRow(r.GetInt32(0), Str(r, 1), Str(r, 2), Str(r, 3), Str(r, 4), Bit(r, 5),
                    repProducts[r.GetInt32(0)].Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()), ct);
            var company = (await RowsAsync(c, tx,
                """
                SELECT TOP (1) namaPerusahaan, alamatPerusahaan, kotaPerusahaan, noTelponPerusahaan, emailPerusahaan, footerText1, footerText2, ppn, isDiskonMerek
                FROM dbo.tPerusahaan
                """,
                r => (Name: Str(r, 0), Address: Str(r, 1), City: Str(r, 2), Phone: Str(r, 3), Email: Str(r, 4), Footer1: Str(r, 5), Footer2: Str(r, 6),
                    Vat: Num(r, 7, "tPerusahaan.ppn", "1"), BrandDiscount: Bit(r, 8)), ct)).FirstOrDefault();
            var priceCode = (await RowsAsync(c, tx, "SELECT TOP (1) H1, H2, H3, H4, H5, H6, H7, H8, H9, H0, X2, X3, X4, X5, X6, X7, X8, X9 FROM dbo.tKodeUang",
                r =>
                {
                    string[] keys = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "x2", "x3", "x4", "x5", "x6", "x7", "x8", "x9"];
                    var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
                    for (var i = 0; i < keys.Length; i++)
                    {
                        if (Str(r, i) is { } v)
                            map[keys[i]] = v;
                    }
                    return (IReadOnlyDictionary<string, string>)map;
                }, ct)).FirstOrDefault() ?? new SortedDictionary<string, string>();
            var batches = await RowsAsync(c, tx, "SELECT idStok, noBarang, tanggalStok, stok, hargaBeli FROM dbo.tStok WHERE noBarang IS NOT NULL",
                r => new StockBatch(r.GetString(1).Trim(), r.GetString(0), r.IsDBNull(2) ? null : r.GetDateTime(2),
                    Num(r, 3, "tStok.stok", r.GetString(0)), Num(r, 4, "tStok.hargaBeli", r.GetString(0))), ct);

            var companyRow = company.Name is null && company.Address is null && company.Footer1 is null && priceCode.Count == 0 && company == default
                ? null
                : new CompanyRow(company.Name, company.Address, company.City, company.Phone, company.Email, company.Footer1, company.Footer2,
                    company.Vat, company.BrandDiscount, priceCode);
            var data = new Rms2Data(brands, categories, units, products, productUnits, contacts, reps, companyRow, PurchaseCosts.Compute(batches),
                _issues.ToList());
            return (data, c.DataSource, c.Database);
        }
        finally
        {
            await tx.RollbackAsync(CancellationToken.None);      // read only: nothing to keep, ever
        }
    }

    private static async Task<List<T>> RowsAsync<T>(SqlConnection c, SqlTransaction tx, string sql, Func<SqlDataReader, T> map, CancellationToken ct)
    {
        await using var command = new SqlCommand(sql, c, tx) { CommandTimeout = 300 };
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<T>();
        while (await reader.ReadAsync(ct))
            rows.Add(map(reader));
        return rows;
    }

    private static string? Str(SqlDataReader r, int i) => r.IsDBNull(i) ? null : Rms2Values.Text(r.GetValue(i).ToString());

    private static int? Int(SqlDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToInt32(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);

    private static bool? Bit(SqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetBoolean(i);

    private decimal? Num(SqlDataReader r, int i, string field, string key)
    {
        if (r.IsDBNull(i))
            return null;
        var value = r.GetDouble(i);
        if (Rms2Values.IsUnusable(value))
            _issues.Add(new ExportIssue(field, key, $"Nilai FLOAT {value} tidak bisa disimpan (bukan angka atau terlalu besar); diisi kosong."));
        return Rms2Values.Round4(value);
    }
}
