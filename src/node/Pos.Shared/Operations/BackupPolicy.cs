using System.Globalization;

namespace Pos.Shared.Operations;

/// <summary>A backup file found in the backup folder.</summary>
public sealed record BackupFile(string Name, DateTime WrittenUtc);

/// <summary>What the node knows about its backups (kept across restarts).</summary>
/// <param name="LastAttemptAt">Start of the last run, successful or not.</param>
/// <param name="LastSuccessAt">End of the last successful run.</param>
/// <param name="LastError">Error of the last run when it failed (null after a success).</param>
public sealed record BackupState(DateTime? LastAttemptAt, DateTime? LastSuccessAt, string? LastError, string? LastFile, long? LastSizeBytes);

/// <summary>
/// Daily database backup rules (no I/O): the file name, which old files to delete and the health status. A failed or
/// late backup is a WARNING (the node keeps selling), never an error.
/// </summary>
public static class BackupPolicy
{
    public const string Ok = "ok";
    public const string Warning = "warning";

    /// <summary>Not run yet since the node was installed.</summary>
    public const string Pending = "pending";

    public const string Extension = ".sql.gz";

    /// <summary>A daily backup older than this (hours) is late: one missed night plus slack.</summary>
    public const int MaxAgeHours = 26;

    /// <summary><c>TK01-20261211-010000.sql.gz</c> (UTC), so names sort by time.</summary>
    public static string FileName(string nodeCode, DateTime utc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeCode);
        var safe = new string(nodeCode.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        return $"{safe}-{utc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}{Extension}";
    }

    /// <summary>
    /// Backup files (<see cref="Extension"/>) older than <paramref name="keepDays"/> days. The newest backup is never
    /// deleted, also when every backup is old (backups failing for weeks must not leave the node with none).
    /// </summary>
    public static IReadOnlyList<string> Expired(IEnumerable<BackupFile> files, DateTime nowUtc, int keepDays)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(keepDays, 1);
        var backups = files.Where(f => f.Name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.WrittenUtc).ToList();
        var limit = nowUtc.AddDays(-keepDays);
        return backups.Skip(1).Where(f => f.WrittenUtc < limit).Select(f => f.Name).ToList();
    }

    /// <summary>
    /// ok = the last run succeeded within <see cref="MaxAgeHours"/>; warning = the last run failed, or the last success
    /// is too old, or a run was attempted and never succeeded; pending = never run.
    /// </summary>
    public static string Status(BackupState state, DateTime nowUtc)
    {
        if (state.LastAttemptAt is null && state.LastSuccessAt is null)
            return Pending;
        if (state.LastError is not null || state.LastSuccessAt is null)
            return Warning;
        return nowUtc - state.LastSuccessAt.Value > TimeSpan.FromHours(MaxAgeHours) ? Warning : Ok;
    }

    /// <summary>Short Indonesian text for screens (HQ monitoring, health).</summary>
    public static string Text(BackupState state, DateTime nowUtc) => Status(state, nowUtc) switch
    {
        Pending => "Backup belum pernah berjalan.",
        Ok => "Backup terakhir berhasil.",
        _ when state.LastError is not null => $"Backup terakhir gagal: {state.LastError}",
        _ when state.LastSuccessAt is null => "Backup belum pernah berhasil.",
        _ => $"Backup terakhir lebih dari {MaxAgeHours} jam lalu.",
    };
}
