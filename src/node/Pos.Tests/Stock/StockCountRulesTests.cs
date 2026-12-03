using Pos.Shared.Stock;

namespace Pos.Tests.Stock;

public class StockCountRulesTests
{
    private static readonly DateTime T1 = new(2026, 12, 3, 2, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime T2 = T1.AddMinutes(30);

    [Fact]
    public void Any_unit_is_counted_in_base_units_and_zero_is_a_valid_count()
    {
        Assert.Equal(36m, StockCountRules.ToBase(3m, 12m, allowDecimal: false, "BOX"));
        Assert.Equal(0m, StockCountRules.ToBase(0m, 12m, allowDecimal: false, "BOX"));
        Assert.Equal(1.25m, StockCountRules.ToBase(1.25m, 1m, allowDecimal: true, "KG"));
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(1.5, false)]
    public void Negative_and_fractions_of_whole_units_are_refused(double qty, bool allowDecimal)
    {
        var ex = Assert.Throws<StockCountException>(() => StockCountRules.ToBase((decimal)qty, 1m, allowDecimal, "PCS"));
        Assert.Equal("invalid_quantity", ex.Code);
    }

    [Fact]
    public void The_first_count_takes_the_system_stock_of_that_moment()
    {
        Assert.Equal(new CountState(10m, 12m, T1), StockCountRules.Apply(null, 10m, CountMode.New, 12m, T1));
    }

    [Fact]
    public void A_second_scan_needs_tambah_or_ganti()
    {
        var first = new CountState(10m, 12m, T1);
        Assert.Equal("already_counted", Assert.Throws<StockCountException>(() =>
            StockCountRules.Apply(first, 5m, CountMode.New, 11m, T2)).Code);

        // Tambah: more found, the moment of the first count (and its system stock) stays.
        Assert.Equal(new CountState(15m, 12m, T1), StockCountRules.Apply(first, 5m, CountMode.Add, 11m, T2));
        // Ganti: counted again now, against the system stock of now (a sale happened in between).
        Assert.Equal(new CountState(5m, 11m, T2), StockCountRules.Apply(first, 5m, CountMode.Replace, 11m, T2));
    }

    [Fact]
    public void Uncounted_works_per_bucket_so_a_second_expiry_of_a_counted_product_still_needs_a_decision()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        var c = Guid.CreateVersion7();
        var e1 = new DateOnly(2027, 1, 31);
        var e2 = new DateOnly(2027, 2, 28);

        var result = StockCountRules.Uncounted(
            [(a, e1, 5m), (a, e2, 2m), (b, null, 0m), (c, null, -3m)],
            [(a, e1)]);

        Assert.Equal([(a, (DateOnly?)e2), (c, null)], result);
    }
}
