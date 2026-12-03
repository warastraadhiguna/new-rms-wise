using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pos.Shared.Units;

namespace Pos.Tests.Units;

/// <summary>
/// docs/fixtures/stock-display.json is shared with the HQ stock page (PHP port of <see cref="StockDisplay"/>):
/// both must give <c>expected</c>. C# is the reference: POS_UPDATE_FIXTURES=1 writes its own output into the file.
/// </summary>
public class StockDisplayFixtureTests
{
    [Fact]
    public void StockDisplayFixture_matches_the_formatter()
    {
        var path = Path.Combine(RepoRoot(), "docs", "fixtures", "stock-display.json");
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        var update = Environment.GetEnvironmentVariable("POS_UPDATE_FIXTURES") == "1";
        var cases = root["cases"]!.AsArray();

        foreach (var c in cases)
        {
            var actual = StockDisplay.Format(
                decimal.Parse(c!["base_qty"]!.GetValue<string>(), CultureInfo.InvariantCulture),
                c["unit"]!.GetValue<string>(),
                decimal.Parse(c["conversion"]!.GetValue<string>(), CultureInfo.InvariantCulture),
                c["base_unit"]!.GetValue<string>(),
                c["base_allows_decimal"]!.GetValue<bool>());
            if (update)
                c["expected"] = actual;
            else
                Assert.Equal(c["expected"]!.GetValue<string>(), actual);
        }

        if (update)
            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n");
        Assert.NotEmpty(cases);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "database", "migrations")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
