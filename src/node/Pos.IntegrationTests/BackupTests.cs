using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Pos.IntegrationTests.Infrastructure;
using Pos.NodeService.Operations;
using Pos.Shared.Operations;

namespace Pos.IntegrationTests;

/// <summary>
/// The daily backup (Tugas 18a) with the real mysqldump against pos_test: a gzipped dump in the backup folder, old
/// files removed (the newest kept), the state in sync_state and /health; a failure is a warning, not an error.
/// mysqldump: POS_TEST_MYSQLDUMP, WAMP (C:\wamp64\bin\mysql\*\bin) or the MySQL 8.4 default path; skipped when none.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class BackupTests(DatabaseFixture db)
{
    private static readonly string? Mysqldump = FindMysqldump();

    private static string? FindMysqldump()
    {
        if (Environment.GetEnvironmentVariable("POS_TEST_MYSQLDUMP") is { Length: > 0 } env && File.Exists(env))
            return env;
        if (File.Exists(BackupOptions.DefaultMysqldump))
            return BackupOptions.DefaultMysqldump;
        const string wamp = @"C:\wamp64\bin\mysql";
        return Directory.Exists(wamp)
            ? Directory.EnumerateDirectories(wamp).Select(d => Path.Combine(d, "bin", "mysqldump.exe")).Where(File.Exists).Order().LastOrDefault()
            : null;
    }

    private NodeServiceFactory Factory(string folder, string mysqldump) => new(db, settings: new Dictionary<string, string?>
    {
        ["Backup:Folder"] = folder, ["Backup:MysqldumpPath"] = mysqldump, ["Backup:KeepDays"] = "14",
    });

    private async Task ClearStateAsync()
    {
        await using var c = await db.Factory.OpenAsync();
        await c.ExecuteAsync("DELETE FROM sync_state WHERE state_key LIKE 'backup.%'");
    }

    [DatabaseFact]
    public async Task A_backup_is_a_gzipped_dump_old_files_are_removed_and_health_shows_it()
    {
        if (Mysqldump is null)
            return;                                            // no mysqldump on this PC
        var folder = Path.Combine(Path.GetTempPath(), "pos-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var old = Path.Combine(folder, "TK01-20261101-010000.sql.gz");
        var recent = Path.Combine(folder, "TK01-20261210-010000.sql.gz");
        File.WriteAllText(old, "old");
        File.WriteAllText(recent, "recent");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-20));
        File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddDays(-1));
        await using var factory = Factory(folder, Mysqldump);
        try
        {
            using var client = factory.CreateClient();
            var state = await factory.Services.GetRequiredService<BackupService>().RunAsync(CancellationToken.None);

            Assert.Null(state.LastError);
            Assert.Equal(BackupPolicy.Ok, BackupPolicy.Status(state, DateTime.UtcNow));
            var file = Path.Combine(folder, state.LastFile!);
            Assert.StartsWith("TK01-", state.LastFile);
            await using (var gzip = new GZipStream(File.OpenRead(file), CompressionMode.Decompress))
            using (var reader = new StreamReader(gzip))
                Assert.Contains("CREATE TABLE `stock_ledger`", await reader.ReadToEndAsync());
            Assert.False(File.Exists(old));                                       // older than 14 days
            Assert.True(File.Exists(recent));
            Assert.Empty(Directory.EnumerateFiles(folder, "*.cnf"));              // the password file is gone
            Assert.Empty(Directory.EnumerateFiles(folder, "*.partial"));

            var (status, health) = await client.GetAsync("/health", null);
            Assert.Equal(HttpStatusCode.OK, status);
            var backup = health.GetProperty("backup");
            Assert.Equal(("ok", state.LastFile), (backup.Str("status"), backup.Str("last_file")));

            // Stored: a restarted service knows its last backup.
            await using var c = await db.Factory.OpenAsync();
            Assert.Equal(state.LastFile, await c.ExecuteScalarAsync<string>("SELECT state_value FROM sync_state WHERE state_key = 'backup.last_file'"));
        }
        finally
        {
            await ClearStateAsync();
            Directory.Delete(folder, recursive: true);
        }
    }

    [DatabaseFact]
    public async Task A_failed_backup_is_a_warning_in_health_with_the_reason_and_the_node_keeps_working()
    {
        var folder = Path.Combine(Path.GetTempPath(), "pos-backup-" + Guid.NewGuid().ToString("N"));
        await using var factory = Factory(folder, @"C:\nowhere\mysqldump.exe");
        try
        {
            using var client = factory.CreateClient();
            var state = await factory.Services.GetRequiredService<BackupService>().RunAsync(CancellationToken.None);
            Assert.Contains("mysqldump tidak ditemukan", state.LastError);

            var (status, health) = await client.GetAsync("/health", null);
            Assert.Equal(HttpStatusCode.OK, status);                               // a warning, not degraded
            Assert.Equal("warning", health.Str("status"));
            var backup = health.GetProperty("backup");
            Assert.Equal("warning", backup.Str("status"));
            Assert.StartsWith("Backup terakhir gagal: mysqldump tidak ditemukan", backup.Str("text"));
            Assert.Equal(JsonValueKind.Null, backup.GetProperty("last_success_at").ValueKind);
        }
        finally
        {
            await ClearStateAsync();
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }
}
