using Dapper;
using MySqlConnector;
using Pos.NodeService.Data;
using Pos.NodeService.Documents;
using Pos.NodeService.Nodes;
using Pos.NodeService.Sync;
using Pos.Shared.Documents;
using Pos.Shared.Stock;
using Pos.Shared.Sync;

namespace Pos.NodeService.Stock;

/// <summary>
/// After HQ approves a stock count (stock_count_approvals, pulled with the master data) this node makes its adjustment:
/// one stock_adjustments row (system reason STOCK_COUNT "Selisih stok opname", or OPENING "Saldo awal" for a Stok Awal
/// count; stock_count_id set) with a line per counted bucket whose
/// counted_qty differs from system_qty, adjusted by exactly counted − system (NOT recomputed from today's balance: sales
/// after a bucket was counted stay sold). Ledger, balances and the outbox row in one transaction. Idempotent: the unique
/// stock_count_id makes one approval one adjustment, also when two cycles race. A rejection changes nothing.
/// </summary>
public sealed class StockCountAdjuster(TransactionRunner runner, NodeIdentity nodeIdentity, TimeProvider clock, ILogger<StockCountAdjuster> logger)
{
    public const string Approved = "APPROVED";

    /// <returns>How many adjustments were made.</returns>
    public async Task<int> ApplyApprovedAsync(CancellationToken ct = default)
    {
        NodeInfo node;
        try
        {
            node = await nodeIdentity.GetAsync(ct);
        }
        catch (NodeNotFoundException)
        {
            return 0;
        }
        IReadOnlyList<(Guid CountId, Guid DecidedBy)> pending;
        await using (var c = await runner.ConnectionFactory.OpenAsync(ct))
        {
            pending = (await c.QueryAsync<(Guid, Guid)>(new CommandDefinition(
                """
                SELECT s.id, a.decided_by FROM stock_count_approvals a JOIN stock_counts s ON s.id = a.stock_count_id
                WHERE a.decision = @Approved AND s.node_id = @Id
                  AND NOT EXISTS (SELECT 1 FROM stock_adjustments x WHERE x.stock_count_id = s.id)
                """, new { Approved, node.Id }, cancellationToken: ct))).ToList();
        }

        var made = 0;
        foreach (var (countId, decidedBy) in pending)
        {
            try
            {
                if (await runner.RunAsync((c, tx, token) => AdjustAsync(c, tx, node, countId, decidedBy, token), "Stock count adjustment", ct))
                    made++;
            }
            catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
            {
                // Another cycle made it first: one approval, one adjustment.
            }
        }
        return made;
    }

    private async Task<bool> AdjustAsync(MySqlConnection c, MySqlTransaction tx, NodeInfo node, Guid countId, Guid decidedBy, CancellationToken ct)
    {
        var count = await c.QuerySingleAsync<(Guid LocationId, string Number, string Kind)>(new CommandDefinition(
            "SELECT location_id, number, kind FROM stock_counts WHERE id = @countId FOR UPDATE", new { countId }, tx, cancellationToken: ct));
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM stock_adjustments WHERE stock_count_id = @countId", new { countId }, tx, cancellationToken: ct)) > 0)
            return false;
        var opening = count.Kind == StockCountRules.Opening;
        var reasonCode = StockCountRules.AdjustmentReason(count.Kind);
        var reason = await c.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            "SELECT id FROM reasons WHERE type = 'ADJUSTMENT' AND code = @reasonCode AND deleted_at IS NULL LIMIT 1",
            new { reasonCode }, tx, cancellationToken: ct));
        if (reason is null)
        {
            logger.LogWarning("Stock count {Number} is approved but system reason {Reason} (ADJUSTMENT) is missing; it waits for master data.",
                count.Number, reasonCode);
            return false;
        }

        var lines = (await c.QueryAsync<(Guid ProductId, DateTime? ExpiryDate, decimal Difference)>(new CommandDefinition(
            """
            SELECT product_id, expiry_date, counted_qty - system_qty FROM stock_count_lines
            WHERE stock_count_id = @countId AND counted_qty <> system_qty ORDER BY counted_at
            """, new { countId }, tx, cancellationToken: ct))).ToList();
        var now = clock.GetUtcNow().UtcDateTime;
        var id = Guid.CreateVersion7();
        var number = await DocumentNumbering.NextAsync(c, tx, node, DocumentTypes.StockAdjustment, now, ct);
        await c.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO stock_adjustments (id, node_id, number, location_id, reason_id, stock_count_id, adjusted_at, notes, created_by)
            VALUES (@id, @nodeId, @number, @LocationId, @reason, @countId, @now, @notes, @decidedBy)
            """,
            new { id, nodeId = node.Id, number, count.LocationId, reason, countId, now, notes = $"{(opening ? "Stok Awal" : "Opname")} {count.Number} disetujui pusat", decidedBy },
            tx, cancellationToken: ct));

        var movements = new List<(StockDocumentLine, DateOnly?, decimal)>();
        foreach (var line in lines)
        {
            var lineId = Guid.CreateVersion7();
            await c.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO stock_adjustment_lines (id, stock_adjustment_id, product_id, expiry_date, base_qty)
                VALUES (@lineId, @id, @ProductId, @ExpiryDate, @Difference)
                """, new { lineId, id, line.ProductId, line.ExpiryDate, line.Difference }, tx, cancellationToken: ct));
            movements.Add((new StockDocumentLine(node.Id, count.LocationId, line.ProductId, StockDocTypes.Adjustment, id, lineId, now),
                line.ExpiryDate is { } e ? DateOnly.FromDateTime(e) : null, line.Difference));
        }
        await StockPostingService.PostExactWithinAsync(c, tx, movements, ct);
        await OutboxWriter.WriteAsync(c, tx, SyncDocTypes.StockAdjustment, id, 1, ct);
        logger.LogInformation("Stock count {Number} approved: adjustment {Adjustment} with {Lines} lines.", count.Number, number, lines.Count);
        return true;
    }
}
