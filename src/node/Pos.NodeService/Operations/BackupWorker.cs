using Pos.NodeService.Nodes;
using Pos.Shared.Operations;
using Pos.Shared.Time;

namespace Pos.NodeService.Operations;

/// <summary>
/// Loads the last backup state, backs up at once when the last success is older than a day (<c>Backup:RunOnStartupWhenLate</c>),
/// then every day at <c>Backup:DailyAt</c> (branch time, default 01:00). <c>Backup:Enabled</c> = false switches it off.
/// </summary>
public sealed class BackupWorker(
    BackupService backups, BackupOptions options, BackupStatus status, NodeIdentity nodeIdentity, TimeProvider clock,
    ILogger<BackupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            await backups.LoadAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Backup state could not be read: {Error}", ex.Message);
        }
        if (!options.Enabled)
        {
            logger.LogWarning("Daily database backup is disabled (Backup:Enabled = false).");
            return;
        }
        if (!DailySchedule.TryParseTime(options.DailyAt, out var dailyAt))
        {
            logger.LogError("Backup:DailyAt '{Value}' is not a time (HH:mm); using 01:00.", options.DailyAt);
            dailyAt = new TimeOnly(1, 0);
        }

        var last = status.State.LastSuccessAt;
        if (options.RunOnStartupWhenLate && (last is null || clock.GetUtcNow().UtcDateTime - last.Value > TimeSpan.FromHours(BackupPolicy.MaxAgeHours)))
            await backups.RunAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var timeZone = await TimeZoneAsync(stoppingToken);
            var now = clock.GetUtcNow().UtcDateTime;
            var next = DailySchedule.NextUtc(now, dailyAt, timeZone);
            logger.LogInformation("Next database backup at {Next:u} ({Local} {TimeZone}).", next, dailyAt, timeZone.Id);
            try
            {
                await Task.Delay(next - now, clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await backups.RunAsync(stoppingToken);
        }
    }

    private async Task<TimeZoneInfo> TimeZoneAsync(CancellationToken ct)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById((await nodeIdentity.GetAsync(ct)).TimeZone);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return TimeZoneInfo.Local;
        }
    }
}
