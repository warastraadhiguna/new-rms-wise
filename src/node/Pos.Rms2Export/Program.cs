using Microsoft.Data.SqlClient;
using Pos.Rms2Export;

// Pos.Rms2Export: reads the master data of an RMS 2 SQL Server database (read only) into one zip package for HQ's
// "Import RMS 2" (Tugas 17b).
//   Pos.Rms2Export --connection "Server=.\SQLEXPRESS;Database=RMSV2;Integrated Security=true;TrustServerCertificate=true" --out rms2.zip
const string Usage = """
    Pemakaian:
      Pos.Rms2Export --connection "<connection string SQL Server RMS 2>" --out <paket.zip>
    Contoh:
      Pos.Rms2Export --connection "Server=.\SQLEXPRESS;Database=RMSV2;Integrated Security=true;TrustServerCertificate=true" --out rms2.zip
    Program ini hanya MEMBACA database RMS 2; tidak ada yang diubah.
    """;

string? Arg(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

var connection = Arg("--connection");
var output = Arg("--out");
if (string.IsNullOrWhiteSpace(connection) || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine(Usage);
    return 2;
}

try
{
    var (data, server, database) = await new Rms2Reader(connection).ReadAsync();
    var manifest = PackageWriter.Write(output, data, server, database, DateTime.UtcNow);
    Console.WriteLine($"Paket RMS 2 ditulis: {Path.GetFullPath(output)}");
    foreach (var (entity, count) in manifest.Counts)
        Console.WriteLine($"  {entity,-15} {count,8}");
    if (manifest.Issues.Count > 0)
        Console.WriteLine($"  {manifest.Issues.Count} nilai FLOAT tidak terpakai (lihat manifest.json).");
    return 0;
}
catch (SqlException ex)
{
    Console.Error.WriteLine($"Gagal membaca database RMS 2: {ex.Message}");
    return 1;
}
