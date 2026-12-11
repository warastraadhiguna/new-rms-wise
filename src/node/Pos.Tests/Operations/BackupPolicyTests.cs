using Pos.Shared.Operations;

namespace Pos.Tests.Operations;

public class BackupPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 18, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void File_names_sort_by_time_and_keep_only_safe_characters()
    {
        Assert.Equal("TK01-20261211-180000.sql.gz", BackupPolicy.FileName("TK01", Now));
        Assert.Equal("TK_01-20261211-180000.sql.gz", BackupPolicy.FileName("TK 01", Now));
        Assert.Throws<ArgumentException>(() => BackupPolicy.FileName(" ", Now));
    }

    [Fact]
    public void Files_older_than_the_retention_are_expired_but_other_files_are_untouched()
    {
        var files = new[]
        {
            new BackupFile("TK01-a.sql.gz", Now.AddDays(-1)),
            new BackupFile("TK01-b.sql.gz", Now.AddDays(-14).AddMinutes(1)),   // just inside 14 days
            new BackupFile("TK01-c.sql.gz", Now.AddDays(-15)),
            new BackupFile("notes.txt", Now.AddDays(-100)),                    // not a backup
        };
        Assert.Equal(["TK01-c.sql.gz"], BackupPolicy.Expired(files, Now, 14));
    }

    [Fact]
    public void The_newest_backup_is_kept_even_when_every_backup_is_old()
    {
        var files = new[] { new BackupFile("old.sql.gz", Now.AddDays(-40)), new BackupFile("older.sql.gz", Now.AddDays(-50)) };
        Assert.Equal(["older.sql.gz"], BackupPolicy.Expired(files, Now, 14));
        Assert.Empty(BackupPolicy.Expired([], Now, 14));
        Assert.Throws<ArgumentOutOfRangeException>(() => BackupPolicy.Expired(files, Now, 0));
    }

    [Theory]
    [InlineData(null, null, null, "pending")]
    [InlineData(-2.0, -1.9, null, "ok")]
    [InlineData(-1.0, -27.0, "mysqldump not found", "warning")]          // last run failed
    [InlineData(-1.0, null, "access denied", "warning")]                 // never succeeded
    [InlineData(-30.0, -30.0, null, "warning")]                          // late
    public void Status_is_ok_pending_or_warning_never_an_error(double? attemptHoursAgo, double? successHoursAgo, string? error, string expected)
    {
        var state = new BackupState(attemptHoursAgo is { } a ? Now.AddHours(a) : null, successHoursAgo is { } s ? Now.AddHours(s) : null, error, null, null);
        Assert.Equal(expected, BackupPolicy.Status(state, Now));
        Assert.False(string.IsNullOrWhiteSpace(BackupPolicy.Text(state, Now)));
    }

    [Fact]
    public void The_text_names_the_error()
    {
        var failed = new BackupState(Now, Now.AddHours(-3), "mysqldump not found", null, null);
        Assert.Equal("Backup terakhir gagal: mysqldump not found", BackupPolicy.Text(failed, Now));
    }
}
