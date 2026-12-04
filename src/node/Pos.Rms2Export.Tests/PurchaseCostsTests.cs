using Pos.Rms2Export;

namespace Pos.Rms2Export.Tests;

public class PurchaseCostsTests
{
    private static StockBatch B(string product, string id, int day, decimal? remaining, decimal? price) =>
        new(product, id, new DateTime(2026, 10, day), remaining, price);

    [Fact]
    public void Weighted_average_over_batches_still_in_stock()
    {
        // 10 x 1000 + 30 x 1200 = 46000 / 40 = 1150; the empty batch at 5000 does not count.
        var cost = Assert.Single(PurchaseCosts.Compute([B("A", "1", 1, 10m, 1000m), B("A", "2", 2, 30m, 1200m), B("A", "3", 3, 0m, 5000m)]));
        Assert.Equal(("A", 1150m, PurchaseCosts.Weighted, 2), (cost.ProductCode, cost.Cost, cost.Source, cost.Batches));
    }

    [Fact]
    public void Without_stock_left_the_newest_batch_price_is_taken()
    {
        var cost = Assert.Single(PurchaseCosts.Compute([B("A", "1", 1, 0m, 1000m), B("A", "2", 9, -2m, 1300m), B("A", "3", 5, null, 1100m)]));
        Assert.Equal((1300m, PurchaseCosts.Last), (cost.Cost, cost.Source));
    }

    [Fact]
    public void Same_day_ties_are_broken_by_batch_id_and_the_average_is_rounded()
    {
        var last = Assert.Single(PurchaseCosts.Compute([B("A", "S001", 4, 0m, 900m), B("A", "S002", 4, 0m, 950m)]));
        Assert.Equal(950m, last.Cost);
        var avg = Assert.Single(PurchaseCosts.Compute([B("A", "1", 1, 1m, 1000m), B("A", "2", 1, 2m, 1001m)]));
        Assert.Equal(1000.6667m, avg.Cost);
    }

    [Fact]
    public void Batches_without_a_usable_price_are_ignored_and_products_are_separate()
    {
        var costs = PurchaseCosts.Compute([B("A", "1", 1, 5m, null), B("B", "2", 1, 5m, -10m), B("C", "3", 1, 5m, 700m)]);
        Assert.Equal(["C"], costs.Select(c => c.ProductCode));
    }
}
