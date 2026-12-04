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

    /// <summary>Ordinary stock count: the difference is adjusted with reason STOCK_COUNT.</summary>
    public const string Regular = "REGULAR";

    /// <summary>"Stok Awal" (go-live): the opening balance of a location, adjusted with reason OPENING.</summary>
    public const string Opening = "OPENING";

    /// <summary>
    /// Checks a new session. Stok Awal: FULL scope only, only for a location that never had a stock movement, and not
    /// while another Stok Awal of that location is counting, waiting for HQ or approved (only a rejected one can be redone).
    /// </summary>
    /// <exception cref="StockCountException"><c>invalid_kind</c>, <c>invalid_scope</c>, <c>opening_scope</c>,
    /// <c>location_has_stock_history</c>, <c>opening_pending</c>.</exception>
    public static void CheckNew(string kind, string scope, bool locationHasStockHistory, bool openingPending)
    {
        if (kind is not (Regular or Opening))
            throw new StockCountException("invalid_kind", "Jenis opname harus REGULAR atau OPENING.");
        if (scope is not (Full or Partial))
            throw new StockCountException("invalid_scope", "Cakupan harus FULL atau PARTIAL.");
        if (kind != Opening)
            return;
        if (scope != Full)
            throw new StockCountException("opening_scope", "Stok Awal harus cakupan Penuh (semua barang di lokasi).");
        if (locationHasStockHistory)
            throw new StockCountException("location_has_stock_history",
                "Lokasi ini sudah punya transaksi stok; Stok Awal hanya untuk lokasi yang belum pernah dipakai. Pakai opname biasa.");
        if (openingPending)
            throw new StockCountException("opening_pending", "Lokasi ini sudah punya Stok Awal (sedang dihitung, menunggu pusat, atau sudah disetujui).");
    }

    /// <summary>Stok Awal is never blind (there is no system stock to hide); otherwise the setting decides.</summary>
    public static bool IsBlind(string kind, bool blindSetting) => kind != Opening && blindSetting;

    /// <summary>The system reason code of the adjustment made after HQ approves the count.</summary>
    public static string AdjustmentReason(string kind) => kind == Opening ? ReasonCodes.Opening : ReasonCodes.StockCount;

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
