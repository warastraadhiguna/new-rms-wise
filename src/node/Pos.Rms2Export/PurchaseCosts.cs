namespace Pos.Rms2Export;

/// <summary>One tStok batch: remaining qty (smallest unit) and its purchase price per smallest unit.</summary>
public sealed record StockBatch(string ProductCode, string BatchId, DateTime? StockDate, decimal? Remaining, decimal? Price);

/// <param name="Source">WEIGHTED (weighted average of the batches still in stock) or LAST (newest batch price).</param>
public sealed record PurchaseCost(string ProductCode, decimal Cost, string Source, int Batches);

/// <summary>
/// Opening purchase cost per product from tStok (Tugas 17a): the weighted average of hargaBeli over the batches whose
/// remaining stok &gt; 0 (weight = stok); when none has stock left, the hargaBeli of the newest batch (tanggalStok, then
/// idStok). Batches without a price are ignored; a product with no priced batch gets no cost. Rounded to 4 places.
/// </summary>
public static class PurchaseCosts
{
    public const string Weighted = "WEIGHTED";
    public const string Last = "LAST";

    public static IReadOnlyList<PurchaseCost> Compute(IEnumerable<StockBatch> batches)
    {
        var result = new List<PurchaseCost>();
        foreach (var product in batches.Where(b => b.Price is >= 0).GroupBy(b => b.ProductCode, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var inStock = product.Where(b => b.Remaining is > 0).ToList();
            if (inStock.Count > 0)
            {
                var qty = inStock.Sum(b => b.Remaining!.Value);
                var value = inStock.Sum(b => b.Remaining!.Value * b.Price!.Value);
                result.Add(new PurchaseCost(product.Key, decimal.Round(value / qty, 4, MidpointRounding.AwayFromZero), Weighted, inStock.Count));
                continue;
            }
            var last = product.OrderByDescending(b => b.StockDate ?? DateTime.MinValue).ThenByDescending(b => b.BatchId, StringComparer.Ordinal).First();
            result.Add(new PurchaseCost(product.Key, last.Price!.Value, Last, 1));
        }
        return result;
    }
}
