using Pos.Rms2Export;

namespace Pos.Rms2Export.Tests;

public class Rms2ValuesTests
{
    [Theory]
    [InlineData(1499.9999999999998, "1500.0000")]
    [InlineData(0.1 + 0.2, "0.3000")]
    [InlineData(12500d, "12500.0000")]
    [InlineData(-2.5, "-2.5000")]
    [InlineData(0.00005, "0.0001")]
    [InlineData(1234.56789, "1234.5679")]
    public void Float_noise_is_rounded_away_to_4_decimals(double value, string expected) =>
        Assert.Equal(expected, Rms2Values.Round4(value)!.Value.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(1e30)]
    public void Unusable_floats_become_null_and_are_flagged(double value)
    {
        Assert.Null(Rms2Values.Round4(value));
        Assert.True(Rms2Values.IsUnusable(value));
    }

    [Fact]
    public void Null_stays_null_and_is_not_an_issue()
    {
        Assert.Null(Rms2Values.Round4(null));
        Assert.False(Rms2Values.IsUnusable(null));
    }

    [Theory]
    [InlineData("  Gudang  ", "Gudang")]
    [InlineData("Jakarta                                  ", "Jakarta")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void Texts_are_trimmed_and_blank_is_null(string? value, string? expected) => Assert.Equal(expected, Rms2Values.Text(value));
}
