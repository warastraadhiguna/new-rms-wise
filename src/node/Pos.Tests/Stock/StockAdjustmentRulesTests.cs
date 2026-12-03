using Pos.Shared.Stock;

namespace Pos.Tests.Stock;

public class StockAdjustmentRulesTests
{
    private static AdjustmentEntry Line(decimal qty, decimal conversion = 1m, bool allowDecimal = false, bool trackExpiry = false, DateOnly? expiry = null) =>
        new(Guid.CreateVersion7(), "Teh kotak", "BOX", qty, conversion, allowDecimal, trackExpiry, expiry);

    [Fact]
    public void Base_quantities_keep_the_sign_and_the_unit_conversion()
    {
        Assert.Equal([-24m, 3m], StockAdjustmentRules.Validate("rusak tikus", [Line(-2m, 12m), Line(3m)]));
    }

    [Theory]
    [InlineData("", "notes_required")]
    [InlineData("   ", "notes_required")]
    public void Keterangan_is_required(string notes, string code)
    {
        Assert.Equal(code, Assert.Throws<StockCountException>(() => StockAdjustmentRules.Validate(notes, [Line(1m)])).Code);
    }

    [Fact]
    public void Zero_fractions_of_whole_units_missing_expiry_and_no_lines_are_refused()
    {
        Assert.Equal("invalid_quantity", Assert.Throws<StockCountException>(() => StockAdjustmentRules.Validate("x", [Line(0m)])).Code);
        Assert.Equal("invalid_quantity", Assert.Throws<StockCountException>(() => StockAdjustmentRules.Validate("x", [Line(1.5m)])).Code);
        Assert.Equal("expiry_required", Assert.Throws<StockCountException>(() => StockAdjustmentRules.Validate("x", [Line(-1m, trackExpiry: true)])).Code);
        Assert.Equal("no_lines", Assert.Throws<StockCountException>(() => StockAdjustmentRules.Validate("x", [])).Code);
        Assert.Equal([-0.5m], StockAdjustmentRules.Validate("x", [Line(-0.5m, allowDecimal: true)]));
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(-10, false)]
    [InlineData(-11, true)]
    [InlineData(11, true)]
    public void Above_the_limit_in_either_direction_needs_a_supervisor(int qty, bool expected)
    {
        Assert.Equal(expected, StockAdjustmentRules.NeedsApproval([2m, qty], 10m));
    }

    [Fact]
    public void A_limit_of_zero_means_no_approval()
    {
        Assert.False(StockAdjustmentRules.NeedsApproval([-1000m], 0m));
    }
}
