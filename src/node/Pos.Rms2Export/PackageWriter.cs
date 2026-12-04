using System.IO.Compression;
using System.Text.Json;
using Pos.Shared.Sync;

namespace Pos.Rms2Export;

/// <summary>Writes the package zip: manifest.json plus one JSON file per entity (PosJson conventions).</summary>
public static class PackageWriter
{
    public const int Format = 1;

    private static readonly JsonSerializerOptions Json = new(PosJson.Options) { WriteIndented = true };

    public static Manifest Write(string path, Rms2Data data, string server, string database, DateTime exportedAtUtc)
    {
        var files = new Dictionary<string, object?>
        {
            ["brands.json"] = data.Brands,
            ["categories.json"] = data.Categories,
            ["units.json"] = data.Units,
            ["products.json"] = data.Products,
            ["product_units.json"] = data.ProductUnits,
            ["contacts.json"] = data.Contacts,
            ["sales_reps.json"] = data.SalesReps,
            ["company.json"] = data.Company,
            ["purchase_costs.json"] = data.PurchaseCosts,
        };
        var manifest = new Manifest(Format, exportedAtUtc, server, database, new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["brands"] = data.Brands.Count, ["categories"] = data.Categories.Count, ["units"] = data.Units.Count,
            ["products"] = data.Products.Count, ["product_units"] = data.ProductUnits.Count, ["contacts"] = data.Contacts.Count,
            ["sales_reps"] = data.SalesReps.Count, ["purchase_costs"] = data.PurchaseCosts.Count,
        }, data.Issues);

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temp = path + ".tmp";
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            Add(zip, "manifest.json", manifest);
            foreach (var (name, content) in files)
                Add(zip, name, content);
        }
        File.Move(temp, path, overwrite: true);          // never a half-written package under the real name
        return manifest;
    }

    private static void Add(ZipArchive zip, string name, object? content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        JsonSerializer.Serialize(stream, content, content?.GetType() ?? typeof(object), Json);
    }
}
