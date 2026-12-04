namespace Pos.Rms2Export;

// The export package (format 1): one JSON file per entity, snake_case names, decimals as strings with 4 places
// (Pos.Shared PosJson), so HQ's importer (Tugas 17b) reads the same conventions as the sync API. Codes are RMS 2's own
// keys (noBarang, noMerek, ...): the importer maps by them, so a newer package updates instead of duplicating.

public sealed record BrandRow(int Code, string? Name, decimal? DiscountPct);

public sealed record CategoryRow(int Code, string? Name, string? Location);

public sealed record UnitRow(int Code, string? Name, string? Description);

/// <param name="Code">noBarang: the product code, often a barcode too.</param>
public sealed record ProductRow(
    string Code, string? Name, int? BrandCode, int? CategoryCode, string? ShelfLocation, decimal? SecondDiscountPct,
    bool? AllowQtyMultiplier, bool? IsActive, bool? StatusInput);

/// <param name="Conversion">jumlah: how many of the smallest unit.</param>
/// <param name="Price">hargaJual: selling price of this unit.</param>
public sealed record ProductUnitRow(int Id, string? ProductCode, int? UnitCode, short? SortIndex, decimal? Conversion, decimal? Price, bool IsDefault);

/// <param name="IsCustomer">isPelanggan: true customer, false supplier, null unknown.</param>
public sealed record ContactRow(
    string Code, bool? IsCustomer, string? Name, string? CompanyName, string? Address, string? Email, string? Phone, string? BankAccount,
    bool? IsActive, int? LoyaltyPoints);

public sealed record SalesRepRow(int Id, string? Name, string? Phone, string? Notes, string? SupplierCode, bool? IsActive, IReadOnlyList<string> ProductCodes);

/// <param name="PriceCode">tKodeUang: digit → letter (H1..H9, H0 as "1".."9", "0") and repeated zeros (X2..X9 as "x2".."x9").</param>
public sealed record CompanyRow(
    string? Name, string? Address, string? City, string? Phone, string? Email, string? Footer1, string? Footer2, decimal? VatPct,
    bool? BrandDiscount, IReadOnlyDictionary<string, string> PriceCode);

/// <param name="Field">table.column of a FLOAT that could not be kept (NaN, infinity, too large); the value is null.</param>
public sealed record ExportIssue(string Field, string Key, string Message);

public sealed record Manifest(
    int Format, DateTime ExportedAt, string SourceServer, string SourceDatabase, IReadOnlyDictionary<string, int> Counts,
    IReadOnlyList<ExportIssue> Issues);

public sealed record Rms2Data(
    IReadOnlyList<BrandRow> Brands, IReadOnlyList<CategoryRow> Categories, IReadOnlyList<UnitRow> Units, IReadOnlyList<ProductRow> Products,
    IReadOnlyList<ProductUnitRow> ProductUnits, IReadOnlyList<ContactRow> Contacts, IReadOnlyList<SalesRepRow> SalesReps,
    CompanyRow? Company, IReadOnlyList<PurchaseCost> PurchaseCosts, IReadOnlyList<ExportIssue> Issues);
