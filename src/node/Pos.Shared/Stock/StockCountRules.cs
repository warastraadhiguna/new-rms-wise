namespace Pos.Shared.Stock;

/// <summary>How a count of a product/expiry that is already on the session is applied ("Tambah" or "Ganti").</summary>
public enum CountMode
{
    /// <summary>First count of this bucket; refused when it was counted already (the client asks Tambah/Ganti).</summary>
    New,

    /// <summary>"Tambah": more found; adds to the counted quantity, keeps the moment it was first counted.</summary>
    Add,

    /// <summary>"Ganti": counted again; replaces the quantity and takes the system stock of this moment.</summary>
    Replace,
}

/// <summary>A stock count line: base quantities of one product and expiry bucket.</summary>
public sealed record CountState(decimal CountedQty, decimal SystemQty, DateTime CountedAt);

public sealed class StockCountException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Stok Opname rules (no database): entered quantity in any unit → base unit; Tambah/Ganti on a bucket counted before;
/// system_qty is the local balance of the bucket at the moment it is (re)counted (sales go on during the count);
/// for a FULL count the products with system stock that nobody counted must be counted or set to 0 before submitting.
/// </summary>
public static class StockCountRules
{
    public const string Full = "FULL";
    public const string Partial = "PARTIAL";

    /// <exception cref="StockCountException"><c>invalid_quantity</c>.</exception>
    public static decimal ToBase(decimal qty, decimal conversion, bool allowDecimal, string unitCode)
    {
        if (qty < 0)
            throw new StockCountException("invalid_quantity", "Qty hitung tidak boleh minus.");
        if (!allowDecimal && qty != decimal.Truncate(qty))
            throw new StockCountException("invalid_quantity", $"Qty dalam {unitCode} harus bilangan bulat.");
        if (conversion <= 0)
            throw new StockCountException("invalid_quantity", "Konversi satuan tidak valid.");
        return qty * conversion;
    }

    /// <exception cref="StockCountException"><c>already_counted</c> for <see cref="CountMode.New"/> on a counted bucket.</exception>
    public static CountState Apply(CountState? existing, decimal enteredBaseQty, CountMode mode, decimal systemQtyNow, DateTime now)
    {
        if (existing is null)
            return new CountState(enteredBaseQty, systemQtyNow, now);
        return mode switch
        {
            CountMode.Add => existing with { CountedQty = existing.CountedQty + enteredBaseQty },
            CountMode.Replace => new CountState(enteredBaseQty, systemQtyNow, now),
            _ => throw new StockCountException("already_counted", "Barang ini sudah dihitung. Pilih Tambah atau Ganti."),
        };
    }

    /// <summary>
    /// Buckets (product + expiry, null = no expiry) with system stock (not zero, negative included) that have no counted
    /// line: each must be counted or set to 0 before a FULL count is submitted.
    /// </summary>
    public static IReadOnlyList<(Guid ProductId, DateOnly? ExpiryDate)> Uncounted(
        IEnumerable<(Guid ProductId, DateOnly? ExpiryDate, decimal BaseQty)> systemStock,
        IEnumerable<(Guid ProductId, DateOnly? ExpiryDate)> countedBuckets)
    {
        var counted = countedBuckets.ToHashSet();
        return systemStock.Where(s => s.BaseQty != 0 && !counted.Contains((s.ProductId, s.ExpiryDate)))
            .Select(s => (s.ProductId, s.ExpiryDate)).Distinct().ToList();
    }
}
