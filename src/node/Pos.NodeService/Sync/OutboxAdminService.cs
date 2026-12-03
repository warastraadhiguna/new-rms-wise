using System.Text.Json.Nodes;
using Dapper;
using Pos.NodeService.Api;
using Pos.NodeService.Data;

namespace Pos.NodeService.Sync;

/// <param name="Status">"failed" = HQ refused it for good (parked); "waiting" = HQ asked to send it again later.</param>
/// <param name="Number">The document number from its stored rows (e.g. TK01-SL-202611-000123), when it has one.</param>
public sealed record FailedOutboxItem(
    long OutboxId, string DocType, Guid DocId, int RowVersion, string? Number, DateTime CreatedAt, int Attempts,
    string? LastError, string Status, DateTime? FailedAt, DateTime? NextAttemptAt, string TimeZone);

/// <summary>
/// "Dokumen Gagal Sinkron" at the node (permission sync.manage): outbox rows HQ refused, with HQ's reason, and
/// "Kirim ulang" — e.g. after the missing master data was added at HQ. A row is never deleted: sending again only
/// clears the parking (failed_at / next_attempt_at) and wakes the sync worker; HQ decides again.
/// </summary>
public sealed class OutboxAdminService(DbConnectionFactory connections, SyncTrigger trigger, Nodes.NodeIdentity nodeIdentity)
{
    public async Task<IReadOnlyList<FailedOutboxItem>> ListAsync(CancellationToken ct)
    {
        await using var c = await connections.OpenAsync(ct);
        var rows = await c.QueryAsync<Row>(new CommandDefinition(
            """
            SELECT id AS Id, doc_type AS DocType, doc_id AS DocId, row_version AS RowVersion, CAST(payload AS CHAR) AS Payload,
                   created_at AS CreatedAt, attempts AS Attempts, last_error AS LastError, failed_at AS FailedAt, next_attempt_at AS NextAttemptAt
            FROM sync_outbox
            WHERE sent_at IS NULL AND (failed_at IS NOT NULL OR next_attempt_at IS NOT NULL)
            ORDER BY failed_at IS NULL, id
            LIMIT 1000
            """, cancellationToken: ct));
        var tz = (await nodeIdentity.GetAsync(ct)).TimeZone;
        return rows.Select(r => ToItem(r, tz)).ToList();
    }

    public async Task<FailedOutboxItem> ResendAsync(long outboxId, CancellationToken ct)
    {
        await using var c = await connections.OpenAsync(ct);
        var changed = await c.ExecuteAsync(new CommandDefinition(
            """
            UPDATE sync_outbox SET failed_at = NULL, next_attempt_at = NULL
            WHERE id = @outboxId AND sent_at IS NULL AND (failed_at IS NOT NULL OR next_attempt_at IS NOT NULL)
            """, new { outboxId }, cancellationToken: ct));
        if (changed == 0)
            throw ApiException.NotFound("unknown_failed_document", $"Outbox {outboxId} is not a failed or waiting document.");
        trigger.Wake();

        var row = await c.QuerySingleAsync<Row>(new CommandDefinition(
            """
            SELECT id AS Id, doc_type AS DocType, doc_id AS DocId, row_version AS RowVersion, CAST(payload AS CHAR) AS Payload,
                   created_at AS CreatedAt, attempts AS Attempts, last_error AS LastError, failed_at AS FailedAt, next_attempt_at AS NextAttemptAt
            FROM sync_outbox WHERE id = @outboxId
            """, new { outboxId }, cancellationToken: ct));
        return ToItem(row, (await nodeIdentity.GetAsync(ct)).TimeZone) with { Status = "queued" };
    }

    private static FailedOutboxItem ToItem(Row r, string timeZone) => new(
        r.Id, r.DocType, r.DocId, r.RowVersion, Number(r.Payload), DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc), r.Attempts,
        r.LastError, r.FailedAt is null ? "waiting" : "failed",
        r.FailedAt is { } f ? DateTime.SpecifyKind(f, DateTimeKind.Utc) : null,
        r.NextAttemptAt is { } n ? DateTime.SpecifyKind(n, DateTimeKind.Utc) : null, timeZone);

    /// <summary>"number" of the first table's first row (the root of format 2), else none.</summary>
    private static string? Number(string payload)
    {
        try
        {
            var root = JsonNode.Parse(payload);
            return root?["tables"] is JsonArray tables
                ? tables.Select(t => t?["rows"]?[0]?["number"]).FirstOrDefault(n => n is not null)?.GetValue<string>()
                : root?["number"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private sealed record Row(long Id, string DocType, Guid DocId, int RowVersion, string Payload, DateTime CreatedAt, int Attempts,
        string? LastError, DateTime? FailedAt, DateTime? NextAttemptAt);
}

/// <summary>Wakes the sync worker before its pause ends (after "Kirim ulang").</summary>
public sealed class SyncTrigger
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Wake()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // already woken
        }
    }

    /// <summary>Waits for <paramref name="delay"/> or until <see cref="Wake"/>, whichever comes first.</summary>
    public async Task WaitAsync(TimeSpan delay, CancellationToken ct) => await _signal.WaitAsync(delay, ct);
}
