using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using MySqlConnector;
using Pos.NodeService.Data;
using Pos.NodeService.Hosting;
using Pos.NodeService.Nodes;
using Pos.NodeService.Sync;
using Pos.Shared.Operations;

namespace Pos.NodeService.Operations;

/// <summary>Section <c>Backup</c> of the configuration.</summary>
public sealed class BackupOptions
{
    public bool Enabled { get; init; } = true;

    /// <summary>Full path of mysqldump.exe (e.g. <c>C:\Program Files\MySQL\MySQL Server 8.4\bin\mysqldump.exe</c>).</summary>
    public string MysqldumpPath { get; init; } = DefaultMysqldump;

    /// <summary>Folder of the .sql.gz files; default <c>%ProgramData%\PosNodeService\backups</c>.</summary>
    public string? Folder { get; init; }

    /// <summary>Branch time "HH:mm".</summary>
    public string DailyAt { get; init; } = "01:00";

    public int KeepDays { get; init; } = 14;

    public int TimeoutMinutes { get; init; } = 60;

    /// <summary>At start, back up at once when the last success is older than a day (or there is none).</summary>
    public bool RunOnStartupWhenLate { get; init; } = true;

    public const string DefaultMysqldump = @"C:\Program Files\MySQL\MySQL Server 8.4\bin\mysqldump.exe";

    public string ResolvedFolder => string.IsNullOrWhiteSpace(Folder) ? ServiceHosting.BackupsFolder : Folder;
}

/// <summary>The last backup run as /health and the heartbeat report it (persisted in sync_state across restarts).</summary>
public sealed class BackupStatus
{
    private static readonly BackupState Unknown = new(null, null, null, null, null);
    private BackupState _state = Unknown;

    public BackupState State => Volatile.Read(ref _state);

    public void Set(BackupState state) => Volatile.Write(ref _state, state);

    /// <summary>The stored state read at start; ignored when a backup already ran in this process.</summary>
    public void SetLoaded(BackupState state) => Interlocked.CompareExchange(ref _state, state, Unknown);
}

/// <summary>
/// Daily backup of the node database: mysqldump (single transaction, so selling goes on) streamed through gzip to
/// <c>&lt;node&gt;-yyyyMMdd-HHmmss.sql.gz</c>; files older than <c>Backup:KeepDays</c> (14) are deleted, the newest is always
/// kept. The password goes in a temporary defaults file in the (restricted) backup folder, never on the command line.
/// A failure is logged as a warning and shown in /health and HQ monitoring; it never stops the node.
/// </summary>
public sealed class BackupService(
    BackupOptions options, BackupStatus status, DbConnectionFactory connections, IConfiguration configuration, NodeIdentity nodeIdentity,
    TimeProvider clock, ILogger<BackupService> logger)
{
    public const string AttemptKey = "backup.last_attempt_at";
    public const string SuccessKey = "backup.last_success_at";
    public const string ErrorKey = "backup.last_error";
    public const string FileKey = "backup.last_file";
    public const string SizeKey = "backup.last_size";

    /// <summary>Reads the stored state into <see cref="BackupStatus"/>.</summary>
    public async Task LoadAsync(CancellationToken ct)
    {
        await using var c = await connections.OpenAsync(ct);
        var values = (await Dapper.SqlMapper.QueryAsync<(string Key, string Value)>(c, new Dapper.CommandDefinition(
            "SELECT state_key, state_value FROM sync_state WHERE state_key LIKE 'backup.%'", cancellationToken: ct)))
            .ToDictionary(v => v.Key, v => v.Value);
        DateTime? Time(string key) => values.TryGetValue(key, out var v) && DateTime.TryParse(v, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;
        status.SetLoaded(new BackupState(Time(AttemptKey), Time(SuccessKey), values.GetValueOrDefault(ErrorKey) is { Length: > 0 } e ? e : null,
            values.GetValueOrDefault(FileKey), values.TryGetValue(SizeKey, out var s) && long.TryParse(s, CultureInfo.InvariantCulture, out var n) ? n : null));
    }

    /// <returns>The new state (also stored and logged).</returns>
    public async Task<BackupState> RunAsync(CancellationToken ct)
    {
        var started = clock.GetUtcNow().UtcDateTime;
        var previous = status.State;
        try
        {
            var node = nodeIdentity.Code;
            var folder = options.ResolvedFolder;
            ServiceHosting.EnsureFolder(folder, configuration.GetValue("Security:RestrictDataFolders", ServiceHosting.IsWindowsService));
            var name = BackupPolicy.FileName(node, started);
            var path = Path.Combine(folder, name);
            await DumpAsync(path, folder, ct);
            var size = new FileInfo(path).Length;

            var removed = BackupPolicy.Expired(Directory.EnumerateFiles(folder, "*" + BackupPolicy.Extension)
                .Select(f => new BackupFile(Path.GetFileName(f), File.GetLastWriteTimeUtc(f))), started, options.KeepDays);
            foreach (var old in removed)
                File.Delete(Path.Combine(folder, old));

            var state = new BackupState(started, clock.GetUtcNow().UtcDateTime, null, name, size);
            await SaveAsync(state, ct);
            logger.LogInformation("Backup {File} written ({Size} bytes); {Removed} old backup(s) removed.", name, size, removed.Count);
            return state;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var error = ex.Message.Length > 190 ? ex.Message[..190] : ex.Message;
            var state = previous with { LastAttemptAt = started, LastError = error };
            try
            {
                await SaveAsync(state, ct);
            }
            catch (Exception saveError)
            {
                status.Set(state);
                logger.LogWarning(saveError, "Backup state could not be stored: {Error}", saveError.Message);
            }
            logger.LogWarning(ex, "Backup failed: {Error}", ex.Message);
            return state;
        }
    }

    private async Task DumpAsync(string path, string folder, CancellationToken ct)
    {
        if (!File.Exists(options.MysqldumpPath))
            throw new FileNotFoundException($"mysqldump tidak ditemukan di {options.MysqldumpPath} (atur Backup:MysqldumpPath).");
        var cs = new MySqlConnectionStringBuilder(configuration.GetConnectionString("Pos") ?? "");
        var defaults = Path.Combine(folder, $".dump-{Guid.NewGuid():N}.cnf");
        var partial = path + ".partial";
        try
        {
            await File.WriteAllTextAsync(defaults, $"[client]\npassword=\"{Escape(cs.Password)}\"\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);   // no BOM: mysqldump refuses it
            var start = new ProcessStartInfo(options.MysqldumpPath)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            // --defaults-extra-file must be the first option.
            foreach (var arg in new[]
                     {
                         $"--defaults-extra-file={defaults}", $"--host={cs.Server}", $"--port={cs.Port}", $"--user={cs.UserID}",
                         "--single-transaction", "--quick", "--routines", "--triggers", "--no-tablespaces", "--hex-blob",
                         "--default-character-set=utf8mb4", "--set-gtid-purged=OFF", cs.Database,
                     })
                start.ArgumentList.Add(arg);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(options.TimeoutMinutes));
            using var process = Process.Start(start) ?? throw new InvalidOperationException("mysqldump could not be started.");
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
                await using (var gzip = new GZipStream(file, CompressionLevel.Optimal))
                    await process.StandardOutput.BaseStream.CopyToAsync(gzip, timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException($"mysqldump dihentikan: lebih dari {options.TimeoutMinutes} menit.");
            }
            if (process.ExitCode != 0)
            {
                var message = (await stderr).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault(l => !l.Contains("Using a password", StringComparison.OrdinalIgnoreCase)) ?? "";
                throw new InvalidOperationException($"mysqldump gagal (kode {process.ExitCode}): {message}");
            }
            File.Move(partial, path, overwrite: true);
        }
        finally
        {
            File.Delete(defaults);
            File.Delete(partial);
        }
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private async Task SaveAsync(BackupState state, CancellationToken ct)
    {
        await using (var c = await connections.OpenAsync(ct))
        {
            string Time(DateTime? t) => t?.ToString("O", CultureInfo.InvariantCulture) ?? "";
            await SyncState.SetAsync(c, null, AttemptKey, Time(state.LastAttemptAt), ct);
            await SyncState.SetAsync(c, null, SuccessKey, Time(state.LastSuccessAt), ct);
            await SyncState.SetAsync(c, null, ErrorKey, state.LastError ?? "", ct);
            await SyncState.SetAsync(c, null, FileKey, state.LastFile ?? "", ct);
            await SyncState.SetAsync(c, null, SizeKey, state.LastSizeBytes?.ToString(CultureInfo.InvariantCulture) ?? "", ct);
        }
        status.Set(state);
    }
}
