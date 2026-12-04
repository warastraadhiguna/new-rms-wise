using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Pos.Rms2Export.Tests;

/// <summary>
/// A throw-away RMS 2 database on SQL Server: the ORIGINAL schema (docs/rms2/schema.sql) plus sample data, dirty on
/// purpose. Server: POS_RMS2_TEST_SQL (a connection string without database), else LocalDB (localdb)\MSSQLLocalDB.
/// Without a reachable server the tests are skipped (like the MySQL integration tests).
/// </summary>
public sealed partial class Rms2Database : IAsyncDisposable
{
    private static readonly Lazy<string?> Server = new(FindServer);

    public string ConnectionString { get; }

    private readonly string _name;

    private Rms2Database(string name, string connectionString)
    {
        _name = name;
        ConnectionString = connectionString;
    }

    public static string? Unavailable => Server.Value is null
        ? "SQL Server not available (install LocalDB or set POS_RMS2_TEST_SQL)."
        : null;

    private static string? FindServer()
    {
        var candidates = new[] { Environment.GetEnvironmentVariable("POS_RMS2_TEST_SQL"), @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true" };
        foreach (var candidate in candidates.Where(c => !string.IsNullOrWhiteSpace(c)))
        {
            try
            {
                var cs = new SqlConnectionStringBuilder(candidate) { ConnectTimeout = 15, TrustServerCertificate = true, InitialCatalog = "master" }.ConnectionString;
                using var c = new SqlConnection(cs);
                c.Open();
                return cs;
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException or ArgumentException)
            {
                // try the next one
            }
        }
        return null;
    }

    /// <summary>A new database with the original schema; <paramref name="seed"/> fills it.</summary>
    public static async Task<Rms2Database> CreateAsync(string seed)
    {
        var name = "Rms2Test_" + Guid.NewGuid().ToString("N")[..12];
        await using (var master = new SqlConnection(Server.Value))
        {
            await master.OpenAsync();
            await Exec(master, $"CREATE DATABASE [{name}]");
        }
        var cs = new SqlConnectionStringBuilder(Server.Value) { InitialCatalog = name }.ConnectionString;
        await using (var c = new SqlConnection(cs))
        {
            await c.OpenAsync();
            var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "rms2", "schema.sql"));
            foreach (var batch in GoSeparator().Split(script).Select(b => b.Trim()).Where(b => b.Length > 0 && !b.StartsWith("USE ", StringComparison.OrdinalIgnoreCase)))
                await Exec(c, batch);
            await Exec(c, seed);
        }
        return new Rms2Database(name, cs);
    }

    /// <summary>A checksum of every table's content: equal before and after = nothing was written.</summary>
    public async Task<string> FingerprintAsync()
    {
        await using var c = new SqlConnection(ConnectionString);
        await c.OpenAsync();
        var tables = new List<string>();
        await using (var cmd = new SqlCommand("SELECT name FROM sys.tables ORDER BY name", c))
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            while (await r.ReadAsync())
                tables.Add(r.GetString(0));
        }
        var parts = new List<string>();
        foreach (var table in tables)
        {
            await using var cmd = new SqlCommand($"SELECT COUNT(*), CHECKSUM_AGG(BINARY_CHECKSUM(*)) FROM dbo.[{table}]", c);
            await using var r = await cmd.ExecuteReaderAsync();
            await r.ReadAsync();
            parts.Add($"{table}:{r.GetInt32(0)}:{(r.IsDBNull(1) ? 0 : r.GetInt32(1))}");
        }
        return string.Join("|", parts);
    }

    private static async Task Exec(SqlConnection c, string sql)
    {
        await using var cmd = new SqlCommand(sql, c) { CommandTimeout = 120 };
        await cmd.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        await using var master = new SqlConnection(Server.Value);
        await master.OpenAsync();
        await Exec(master, $"ALTER DATABASE [{_name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_name}]");
    }

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoSeparator();
}

/// <summary>A test that needs SQL Server; skipped with a reason when none is reachable.</summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (Rms2Database.Unavailable is { } reason)
            Skip = reason;
    }
}
