using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using MySqlConnector;
using Pos.NodeService.Data;
using Pos.NodeService.Sync;
using Pos.Shared.Install;

namespace Pos.NodeService.Hosting;

/// <summary>Outcome of <c>configure</c>: errors stop the installer, warnings are shown but it may continue.</summary>
public sealed record ConfigureResult(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    public bool Success => Errors.Count == 0;

    /// <summary>Lines for the installer's result file ("ERROR: …", "WARNING: …", "OK").</summary>
    public string ToText() =>
        string.Join(Environment.NewLine, Errors.Select(e => "ERROR: " + e).Concat(Warnings.Select(w => "WARNING: " + w))
            .DefaultIfEmpty("OK"));
}

/// <summary>
/// <c>Pos.NodeService configure --input &lt;json&gt; [--result &lt;file&gt;] [--test-only]</c>, run by the "PC Server"
/// installer (Tugas 18c). Checks the input, connects to MySQL (InnoDB, utf8mb4, version, time zone), asks HQ's
/// <c>/up</c>; without <c>--test-only</c> it then writes the machine settings (<see cref="ServiceHosting.LocalSettingsPath"/>:
/// connection string, node code, HQ URL, MySQL service name; other keys kept) and stores the sync token with DPAPI. Secrets never reach
/// the log or the result file.
/// </summary>
public sealed class StoreConfigurator(HttpClient http)
{
    public async Task<ConfigureResult> RunAsync(StoreServerInput raw, bool testOnly, string settingsPath, SyncTokenStore tokens, CancellationToken ct)
    {
        var input = raw.Normalized();
        var errors = input.Problems().ToList();
        var warnings = new List<string>();
        if (errors.Count > 0)
            return new ConfigureResult(errors, warnings);

        var connectionString = ConnectionString(input);
        await CheckMySqlAsync(connectionString, input.Database, errors, warnings, ct);
        await CheckHqAsync(input.HqUrl, warnings, ct);
        if (errors.Count > 0 || testOnly)
            return new ConfigureResult(errors, warnings);

        WriteSettings(settingsPath, connectionString, input);
        tokens.Save(input.SyncToken);
        return new ConfigureResult(errors, warnings);
    }

    public static string ConnectionString(StoreServerInput input) => new MySqlConnectionStringBuilder
    {
        Server = input.MysqlHost, Port = (uint)input.MysqlPort, UserID = input.MysqlUser, Password = input.MysqlPassword,
        Database = input.Database,
    }.ConnectionString;

    private static async Task CheckMySqlAsync(string connectionString, string database, List<string> errors, List<string> warnings, CancellationToken ct)
    {
        var builder = new MySqlConnectionStringBuilder(connectionString) { ConnectionTimeout = 8 };
        try
        {
            await using var c = new MySqlConnection(builder.ConnectionString);
            await c.OpenAsync(ct);
            var version = ServerVersionCheck.Evaluate(await c.ExecuteScalarAsync<string>("SELECT VERSION()") ?? "");
            if (!version.Supported)
                errors.Add($"Versi MySQL tidak didukung ({version.Reason}); pasang MySQL 8.4.");
            var engine = await c.ExecuteScalarAsync<string>("SELECT @@default_storage_engine");
            if (!string.Equals(engine, "InnoDB", StringComparison.OrdinalIgnoreCase))
                warnings.Add($"default_storage_engine MySQL = {engine}; atur InnoDB di my.ini (default-storage-engine=InnoDB). Tabel POS tetap dibuat InnoDB.");
            var charset = await c.ExecuteScalarAsync<string>(
                "SELECT default_character_set_name FROM information_schema.schemata WHERE schema_name = @database", new { database });
            if (!string.Equals(charset, "utf8mb4", StringComparison.OrdinalIgnoreCase))
                errors.Add($"Database {database} memakai charset {charset}; wajib utf8mb4 (CREATE DATABASE … CHARACTER SET utf8mb4).");
            var timeZone = await c.ExecuteScalarAsync<string>("SELECT @@global.time_zone");
            if (timeZone is not ("+00:00" or "UTC"))
                warnings.Add($"time_zone MySQL = {timeZone}; disarankan default-time-zone='+00:00' (Node Service tetap memakai UTC per koneksi).");
        }
        catch (MySqlException ex)
        {
            errors.Add($"Tidak bisa tersambung ke MySQL: {ex.Message}");
        }
    }

    private async Task CheckHqAsync(string hqUrl, List<string> warnings, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync(hqUrl + "/up", ct);
            if (!response.IsSuccessStatusCode)
                warnings.Add($"Pusat menjawab {(int)response.StatusCode} di {hqUrl}/up; periksa URL pusat.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            warnings.Add($"Pusat ({hqUrl}) tidak bisa dihubungi sekarang. Node tetap bisa dipasang, tetapi sinkron dan aktivasi perangkat butuh internet.");
        }
    }

    /// <summary>Merges into the existing file: an upgrade or a second run keeps keys the installer does not ask.</summary>
    private static void WriteSettings(string path, string connectionString, StoreServerInput input)
    {
        JsonObject root;
        try
        {
            root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? [] : [];
        }
        catch (JsonException)
        {
            root = [];
        }
        Section(root, "ConnectionStrings")["Pos"] = connectionString;
        Section(root, "Node")["Code"] = input.NodeCode;
        Section(root, "Sync")["HqUrl"] = input.HqUrl;
        if (input.MysqlService is { } service)
            Section(root, "Install")["MySqlService"] = service;          // read by install-service.ps1 on a reinstall
        ServiceHosting.EnsureFolder(Path.GetDirectoryName(Path.GetFullPath(path))!, restrict: OperatingSystem.IsWindows() && ServiceHosting.IsElevated);
        var temp = path + ".tmp";
        File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, overwrite: true);
    }

    private static JsonObject Section(JsonObject root, string name)
    {
        if (root[name] is JsonObject section)
            return section;
        var created = new JsonObject();
        root[name] = created;
        return created;
    }
}
