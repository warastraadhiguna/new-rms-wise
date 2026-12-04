namespace Pos.Rms2Export;

/// <summary>
/// Values out of RMS 2: every money/qty column there is FLOAT, so a stored 1500 can come back as 1499.9999999999998.
/// <see cref="Round4"/> turns it into a decimal with 4 places (via the double's shortest round-trip text, so the noise
/// goes and no exception is possible); NaN, infinity and values outside DECIMAL(18,4) become null and are reported.
/// Texts are trimmed (nchar columns are padded) and blank becomes null.
/// </summary>
public static class Rms2Values
{
    /// <summary>Largest absolute value DECIMAL(18,4) holds.</summary>
    public const decimal MaxDecimal184 = 99_999_999_999_999.9999m;

    public static decimal? Round4(double? value)
    {
        if (value is not { } v || !double.IsFinite(v) || Math.Abs(v) > (double)MaxDecimal184)
            return null;
        // "R" gives the shortest text that round-trips; decimal.Parse of it is exact and never overflows here.
        var exact = decimal.Parse(v.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
        return decimal.Round(exact, 4, MidpointRounding.AwayFromZero);
    }

    /// <summary>True when the FLOAT had a value that <see cref="Round4"/> could not keep (NaN, infinity, too large).</summary>
    public static bool IsUnusable(double? value) => value is { } v && Round4(v) is null;

    public static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
