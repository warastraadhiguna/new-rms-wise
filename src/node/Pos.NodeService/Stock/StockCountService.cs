using System.Text.Json;
using Dapper;
using MySqlConnector;
using Pos.NodeService.Api;
using Pos.NodeService.Data;
using Pos.NodeService.Documents;
using Pos.NodeService.Nodes;
using Pos.NodeService.Sync;
using Pos.Shared.Documents;
using Pos.Shared.Stock;
using Pos.Shared.Sync;

namespace Pos.NodeService.Stock;

public sealed record StockCountOptionDto(Guid Id, string Code, string Name);

/// <param name="Blind">Setting stock.count_blind: counters do not see the system stock while counting.</param>
public sealed record StockCountOptionsDto(IReadOnlyList<StockCountOptionDto> Locations, IReadOnlyList<StockCountOptionDto> Categories, bool Blind);

/// <param name="Scope">FULL or PARTIAL.</param>
/// <param name="CategoryIds">PARTIAL: only these categories (and their sub-categories); empty = only what is counted.</param>
/// <param name="Kind">REGULAR (Stok Opname) or OPENING (Stok Awal: FULL, only for a location without stock history).</param>
public sealed record CreateStockCountRequest(
    Guid Id, Guid LocationId, string Scope, IReadOnlyList<Guid>? CategoryIds = null, string? Notes = null, string Kind = StockCountRules.Regular);

/// <param name="Mode">New (first scan), Add ("Tambah") or Replace ("Ganti").</param>
public sealed record CountLineRequest(Guid ProductUnitId, decimal Qty, DateOnly? ExpiryDate, CountMode Mode = CountMode.New);

public sealed record CountBucket(Guid ProductId, DateOnly? ExpiryDate);

/// <summary>"Anggap 0" for these uncounted buckets (product + expiry).</summary>
public sealed record ZeroProductsRequest(IReadOnlyList<CountBucket>? Buckets);

/// <param name="SystemQty">Null while the session is counted blind.</param>
public sealed record StockCountLineDto(
    Guid Id, Guid ProductId, string Sku, string Name, string BaseUnitCode, string? UnitCode, decimal? EnteredQty, DateOnly? ExpiryDate,
    decimal CountedQty, decimal? SystemQty, bool IsZeroed, DateTime CountedAt, string CountedByName);

/// <param name="Decision">HQ decision APPROVED / REJECTED (pulled), null while waiting or counting.</param>
/// <param name="DecisionNotes">HQ note (required on a rejection).</param>
public sealed record StockCountSummaryDto(
    Guid Id, string Number, Guid LocationId, string LocationCode, string Scope, string Status, DateTime StartedAt, DateTime? SubmittedAt,
    string CreatedByName, int LineCount, string? Notes, string TimeZone, string? Decision = null, string? DecisionNotes = null,
    string Kind = StockCountRules.Regular);

public sealed record StockCountDto(
    Guid Id, string Number, Guid LocationId, string LocationCode, string Scope, IReadOnlyList<Guid> CategoryIds, string Status,
    DateTime StartedAt, DateTime? SubmittedAt, string? Notes, string CreatedByName, string TimeZone, bool Blind,
    IReadOnlyList<StockCountLineDto> Lines, string? Decision = null, string? DecisionNotes = null, string Kind = StockCountRules.Regular);

/// <summary>A bucket (product + expiry) with system stock at the location that nobody counted (FULL scope, before submitting).</summary>
public sealed record UncountedProductDto(Guid ProductId, string Sku, string Name, DateOnly? ExpiryDate, string BaseUnitCode, decimal? SystemQty);

/// <summary>"Lembar Hitung": products at the location (in scope), no quantities.</summary>
public sealed record CountSheetRowDto(string Sku, string Name, string? Category, string BaseUnitCode, bool TrackExpiry);

/// <summary>
/// Stok Opname (stock.count): sessions per location, FULL or PARTIAL (categories), counted from one or several PCs while
/// sales go on. Each line is one product and expiry bucket in base units with system_qty = the local balance of that
/// bucket when it was counted (StockCountRules: Tambah keeps it, Ganti takes the current one). Blind count hides the
/// system stock while COUNTING. A FULL count can be submitted only when every product with system stock was counted or
/// set to 0. Submit locks the session and writes its outbox row (STOCK_COUNT); the adjustment comes after HQ approves.
/// Kind OPENING ("Stok Awal", go-live): FULL, never blind, only for a location without any stock movement, one at a time.
/// </summary>
public sealed class StockCountService(TransactionRunner runner, NodeIdentity nodeIdentity, TimeProvider clock)
{
    public const string Counting = "COUNTING";
    public const string Submitted = "SUBMITTED";
    public const string BlindSetting = "stock.count_blind";

    public async Task<StockCountOptionsDto> OptionsAsync(CancellationToken ct = default)
    {
        var node = await nodeIdentity.GetAsync(ct);
        await using var c = await runner.ConnectionFactory.OpenAsync(ct);
        var locations = (await c.QueryAsync<StockCountOptionDto>(new CommandDefinition(
            "SELECT id AS Id, code AS Code, name AS Name FROM locations WHERE node_id = @Id AND deleted_at IS NULL AND is_active = 1 ORDER BY code",
            new { node.Id }, cancellationToken: ct))).ToList();
        var categories = (await c.QueryAsync<StockCountOptionDto>(new CommandDefinition(
            "SELECT id AS Id, '' AS Code, name AS Name FROM categories WHERE deleted_at IS NULL ORDER BY name", cancellationToken: ct))).ToList();
        return new StockCountOptionsDto(locations, categories, await BlindAsync(c, null, node, ct));
    }

    public async Task<IReadOnlyList<StockCountSummaryDto>> ListAsync(string? status, CancellationToken ct = default)
    {
        var node = await nodeIdentity.GetAsync(ct);
        await using var c = await runner.ConnectionFactory.OpenAsync(ct);
        var rows = await c.QueryAsync<HeaderRow>(new CommandDefinition(
            HeaderSql + " WHERE s.node_id = @nodeId AND (@status = '' OR s.status = @status) ORDER BY s.started_at DESC LIMIT 200",
            new { nodeId = node.Id, status = status ?? "" }, cancellationToken: ct));
        return rows.Select(r => new StockCountSummaryDto(r.Id, r.Number, r.LocationId, r.LocationCode, r.Scope, r.Status, Utc(r.StartedAt),
            r.SubmittedAt is { } s ? Utc(s) : null, r.CreatedByName, (int)r.LineCount, r.Notes, node.TimeZone, r.Decision, r.DecisionNotes, r.Kind)).ToList();
    }

    public async Task<StockCountDto> CreateAsync(CreateStockCountRequest request, Guid userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Id.Version != 7)
            throw ApiException.Unprocessable("invalid_id", "The id must be a UUID v7 generated by the client.");
        Check(request.Kind, request.Scope, history: false, pending: false);
        var node = await nodeIdentity.GetAsync(ct);
        if (await TryGetAsync(request.Id, ct) is { } stored)
            return stored;

        await runner.RunAsync(async (c, tx, token) =>
        {
            var location = await c.ExecuteScalarAsync<Guid?>(new CommandDefinition(
                "SELECT id FROM locations WHERE id = @LocationId AND node_id = @nodeId AND deleted_at IS NULL",
                new { request.LocationId, nodeId = node.Id }, tx, cancellationToken: token));
            if (location is null)
                throw ApiException.Unprocessable("unknown_location", "Lokasi bukan lokasi node ini.");
            if (request.Kind == StockCountRules.Opening)
            {
                // Serialised per location: the location row is locked while the checks and the insert run.
                await c.ExecuteAsync(new CommandDefinition("SELECT id FROM locations WHERE id = @LocationId FOR UPDATE",
                    new { request.LocationId }, tx, cancellationToken: token));
                var history = await c.ExecuteScalarAsync<int>(new CommandDefinition(
                    "SELECT EXISTS (SELECT 1 FROM stock_ledger WHERE location_id = @LocationId)", new { request.LocationId }, tx, cancellationToken: token)) == 1;
                var pending = await c.ExecuteScalarAsync<int>(new CommandDefinition(
                    """
                    SELECT EXISTS (SELECT 1 FROM stock_counts s LEFT JOIN stock_count_approvals a ON a.stock_count_id = s.id
                                   WHERE s.location_id = @LocationId AND s.kind = @Opening AND (a.decision IS NULL OR a.decision <> 'REJECTED'))
                    """, new { request.LocationId, StockCountRules.Opening }, tx, cancellationToken: token)) == 1;
                Check(request.Kind, request.Scope, history, pending);
            }
            var now = clock.GetUtcNow().UtcDateTime;
            var number = await DocumentNumbering.NextAsync(c, tx, node, DocumentTypes.StockCount, now, token);
            var filter = request.Scope == StockCountRules.Partial && request.CategoryIds is { Count: > 0 } ids
                ? JsonSerializer.Serialize(new { category_ids = ids })
                : null;
            await c.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO stock_counts (id, node_id, number, location_id, kind, scope, scope_filter, started_at, status, notes, created_by)
                VALUES (@Id, @nodeId, @number, @LocationId, @Kind, @Scope, @filter, @now, @Counting, @notes, @userId)
                """,
                new
                {
                    request.Id, nodeId = node.Id, number, request.LocationId, request.Kind, request.Scope, filter, now, Counting, userId,
                    notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
                }, tx, cancellationToken: token));
            return 0;
        }, "Stock count", ct);
        return await GetAsync(request.Id, ct);
    }

    public async Task<StockCountDto> GetAsync(Guid id, CancellationToken ct = default) =>
        await TryGetAsync(id, ct) ?? throw ApiException.NotFound("unknown_stock_count", $"Stok opname {id} tidak ada di node ini.");

    /// <summary>Counts one product/expiry: base qty, system stock of this moment; a second scan needs Tambah or Ganti.</summary>
    public async Task<StockCountLineDto> CountAsync(Guid id, CountLineRequest request, Guid userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var node = await nodeIdentity.GetAsync(ct);
        var lineId = await runner.RunAsync(async (c, tx, token) =>
        {
            var session = await LockCountingAsync(c, tx, node, id, token);
            var unit = await c.QuerySingleOrDefaultAsync<UnitRow>(new CommandDefinition(
                """
                SELECT pu.product_id AS ProductId, pu.conversion AS Conversion, u.code AS UnitCode, u.allow_decimal AS AllowDecimal,
                       p.track_expiry AS TrackExpiry, p.category_id AS CategoryId, c.parent_id AS ParentCategoryId
                FROM product_units pu JOIN units u ON u.id = pu.unit_id JOIN products p ON p.id = pu.product_id
                LEFT JOIN categories c ON c.id = p.category_id
                WHERE pu.id = @ProductUnitId AND pu.deleted_at IS NULL AND p.deleted_at IS NULL
                """, new { request.ProductUnitId }, tx, cancellationToken: token))
                ?? throw ApiException.Unprocessable("unknown_product", "Barang tidak ditemukan.");
            if (session.CategoryIds.Count > 0 && !session.CategoryIds.Contains(unit.CategoryId ?? Guid.Empty)
                && !session.CategoryIds.Contains(unit.ParentCategoryId ?? Guid.Empty))
                throw ApiException.Unprocessable("out_of_scope", "Barang ini di luar cakupan opname (kategori).");
            if (unit.TrackExpiry && request.ExpiryDate is null)
                throw ApiException.Unprocessable("expiry_required", "Barang ini wajib diisi tanggal expired.");
            var expiry = unit.TrackExpiry ? request.ExpiryDate : null;

            decimal baseQty;
            try
            {
                baseQty = StockCountRules.ToBase(request.Qty, unit.Conversion, unit.AllowDecimal, unit.UnitCode);
            }
            catch (StockCountException ex)
            {
                throw ApiException.Unprocessable(ex.Code, ex.Message);
            }
            var expiryDate = expiry is { } e ? e.ToDateTime(TimeOnly.MinValue) : (DateTime?)null;
            var existing = await c.QuerySingleOrDefaultAsync<ExistingRow>(new CommandDefinition(
                """
                SELECT id AS Id, counted_qty AS CountedQty, system_qty AS SystemQty, counted_at AS CountedAt FROM stock_count_lines
                WHERE stock_count_id = @id AND product_id = @ProductId AND expiry_key = COALESCE(@expiryDate, '9999-12-31') FOR UPDATE
                """, new { id, unit.ProductId, expiryDate }, tx, cancellationToken: token));
            var systemNow = await c.ExecuteScalarAsync<decimal>(new CommandDefinition(
                """
                SELECT COALESCE(SUM(base_qty), 0) FROM stock_balances
                WHERE location_id = @location AND product_id = @ProductId AND expiry_key = COALESCE(@expiryDate, '9999-12-31')
                """, new { location = session.LocationId, unit.ProductId, expiryDate }, tx, cancellationToken: token));
            var now = clock.GetUtcNow().UtcDateTime;
            CountState state;
            try
            {
                state = StockCountRules.Apply(existing is null ? null : new CountState(existing.CountedQty, existing.SystemQty, existing.CountedAt),
                    baseQty, request.Mode, systemNow, now);
            }
            catch (StockCountException ex)
            {
                throw ApiException.Conflict(ex.Code, ex.Message, new Dictionary<string, object?> { ["counted_qty"] = existing!.CountedQty });
            }
            var lineId = existing?.Id ?? Guid.CreateVersion7();
            await c.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO stock_count_lines (id, stock_count_id, product_id, product_unit_id, expiry_date, system_qty, counted_qty, entered_qty,
                                               is_zeroed, counted_at, counted_by)
                VALUES (@lineId, @id, @ProductId, @ProductUnitId, @expiryDate, @SystemQty, @CountedQty, @Qty, 0, @CountedAt, @userId)
                ON DUPLICATE KEY UPDATE product_unit_id = VALUES(product_unit_id), system_qty = VALUES(system_qty),
                    counted_qty = VALUES(counted_qty), entered_qty = VALUES(entered_qty), is_zeroed = 0,
                    counted_at = VALUES(counted_at), counted_by = VALUES(counted_by)
                """,
                new
                {
                    lineId, id, unit.ProductId, request.ProductUnitId, expiryDate, state.SystemQty, state.CountedQty, request.Qty,
                    state.CountedAt, userId,
                }, tx, cancellationToken: token));
            return lineId;
        }, "Stock count line", ct);

        var count = await GetAsync(id, ct);
        return count.Lines.Single(l => l.Id == lineId);
    }

    /// <summary>FULL scope: products with system stock at the location that nobody counted.</summary>
    public async Task<IReadOnlyList<UncountedProductDto>> UncountedAsync(Guid id, CancellationToken ct = default)
    {
        var node = await nodeIdentity.GetAsync(ct);
        await using var c = await runner.ConnectionFactory.OpenAsync(ct);
        var session = await LoadSessionAsync(c, null, node, id, ct, forUpdate: false);
        var blind = session.Status == Counting && StockCountRules.IsBlind(session.Kind, await BlindAsync(c, null, node, ct));
        return (await UncountedRowsAsync(c, null, session, ct))
            .Select(r => new UncountedProductDto(r.ProductId, r.Sku, r.Name, r.Expiry, r.BaseUnitCode, blind ? null : r.SystemQty)).ToList();
    }

    /// <summary>"Anggap 0": these uncounted buckets (with system stock) are counted as 0.</summary>
    public async Task<StockCountDto> ZeroAsync(Guid id, ZeroProductsRequest request, Guid userId, CancellationToken ct = default)
    {
        var buckets = request?.Buckets ?? [];
        if (buckets.Count == 0)
            throw ApiException.Unprocessable("no_products", "Pilih barang yang dianggap 0.");
        var node = await nodeIdentity.GetAsync(ct);
        await runner.RunAsync(async (c, tx, token) =>
        {
            var session = await LockCountingAsync(c, tx, node, id, token);
            var open = (await UncountedRowsAsync(c, tx, session, token, all: true)).ToDictionary(r => (r.ProductId, r.Expiry));
            var now = clock.GetUtcNow().UtcDateTime;
            foreach (var bucket in buckets.Distinct())
            {
                if (!open.TryGetValue((bucket.ProductId, bucket.ExpiryDate), out var row))
                    throw ApiException.Conflict("already_counted", "Ada barang/expired yang sudah dihitung atau tidak punya stok; tidak bisa dianggap 0.");
                await c.ExecuteAsync(new CommandDefinition(
                    """
                    INSERT INTO stock_count_lines (id, stock_count_id, product_id, expiry_date, system_qty, counted_qty, is_zeroed, counted_at, counted_by)
                    VALUES (@lineId, @id, @ProductId, @expiry, @SystemQty, 0, 1, @now, @userId)
                    """,
                    new
                    {
                        lineId = Guid.CreateVersion7(), id, row.ProductId, expiry = row.Expiry is { } e ? e.ToDateTime(TimeOnly.MinValue) : (DateTime?)null,
                        row.SystemQty, now, userId,
                    }, tx, cancellationToken: token));
            }
            return 0;
        }, "Stock count zero", ct);
        return await GetAsync(id, ct);
    }

    /// <summary>"Ajukan": locked as SUBMITTED, outbox row for HQ. A FULL count needs every product with stock decided.</summary>
    public async Task<StockCountDto> SubmitAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        var node = await nodeIdentity.GetAsync(ct);
        await runner.RunAsync(async (c, tx, token) =>
        {
            var session = await LoadSessionAsync(c, tx, node, id, token, forUpdate: true);
            if (session.Status == Submitted)
                return 0;                                       // sent again: already submitted
            var lines = await c.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM stock_count_lines WHERE stock_count_id = @id", new { id }, tx, cancellationToken: token));
            if (lines == 0)
                throw ApiException.Unprocessable("no_lines", "Belum ada barang yang dihitung.");
            var uncounted = await UncountedRowsAsync(c, tx, session, token);
            if (uncounted.Count > 0)
            {
                throw ApiException.Conflict("uncounted", $"{uncounted.Count} barang/expired punya stok sistem tapi belum dihitung: hitung atau anggap 0.",
                    new Dictionary<string, object?> { ["uncounted_count"] = uncounted.Count });
            }
            await c.ExecuteAsync(new CommandDefinition(
                "UPDATE stock_counts SET status = @Submitted, submitted_at = @now, submitted_by = @userId WHERE id = @id",
                new { Submitted, now = clock.GetUtcNow().UtcDateTime, userId, id }, tx, cancellationToken: token));
            await OutboxWriter.WriteAsync(c, tx, SyncDocTypes.StockCount, id, 1, token);
            return 0;
        }, "Stock count submit", ct);
        return await GetAsync(id, ct);
    }

    /// <summary>
    /// Lembar Hitung: products with a balance row at the location (in the session's categories), no quantities. A Stok
    /// Awal location has no balances yet: every active product.
    /// </summary>
    public async Task<IReadOnlyList<CountSheetRowDto>> SheetAsync(Guid id, CancellationToken ct = default)
    {
        var node = await nodeIdentity.GetAsync(ct);
        await using var c = await runner.ConnectionFactory.OpenAsync(ct);
        var session = await LoadSessionAsync(c, null, node, id, ct, forUpdate: false);
        return (await c.QueryAsync<CountSheetRowDto>(new CommandDefinition(
            """
            SELECT p.sku AS Sku, p.name AS Name, cat.name AS Category, u.code AS BaseUnitCode, p.track_expiry AS TrackExpiry
            FROM products p JOIN units u ON u.id = p.base_unit_id
            LEFT JOIN categories cat ON cat.id = p.category_id
            WHERE p.deleted_at IS NULL
              AND (@opening = 1 AND p.status = 'ACTIVE' OR p.id IN (SELECT product_id FROM stock_balances WHERE location_id = @LocationId))
              AND (@all = 1 OR p.category_id IN @cats OR cat.parent_id IN @cats)
            ORDER BY cat.name, p.name
            """,
            new { session.LocationId, opening = session.Kind == StockCountRules.Opening ? 1 : 0, all = session.CategoryIds.Count == 0 ? 1 : 0, cats = session.CategoryIds.DefaultIfEmpty(Guid.Empty).ToList() },
            cancellationToken: ct))).ToList();
    }

    /// <summary>FULL scope (or <paramref name="all"/>): buckets with a non-zero balance at the location and no counted line.</summary>
    private static async Task<List<UncountedRow>> UncountedRowsAsync(MySqlConnection c, MySqlTransaction? tx, Session session, CancellationToken ct,
        bool all = false)
    {
        if (session.Scope != StockCountRules.Full && !all)
            return [];
        var stock = (await c.QueryAsync<UncountedRow>(new CommandDefinition(
            """
            SELECT b.product_id AS ProductId, p.sku AS Sku, p.name AS Name, b.expiry_key AS ExpiryKey, u.code AS BaseUnitCode,
                   b.base_qty AS SystemQty
            FROM stock_balances b JOIN products p ON p.id = b.product_id JOIN units u ON u.id = p.base_unit_id
            WHERE b.location_id = @LocationId AND b.base_qty <> 0
            ORDER BY p.name, b.expiry_key
            """, new { session.LocationId }, tx, cancellationToken: ct))).ToList();
        var counted = (await c.QueryAsync<(Guid ProductId, DateTime ExpiryKey)>(new CommandDefinition(
            "SELECT product_id, expiry_key FROM stock_count_lines WHERE stock_count_id = @Id", new { session.Id }, tx, cancellationToken: ct)))
            .Select(l => (l.ProductId, StockExpiryKey.FromKey(DateOnly.FromDateTime(l.ExpiryKey))));
        var missing = StockCountRules.Uncounted(stock.Select(s => (s.ProductId, s.Expiry, s.SystemQty)), counted).ToHashSet();
        return stock.Where(s => missing.Contains((s.ProductId, s.Expiry))).ToList();
    }

    private async Task<StockCountDto?> TryGetAsync(Guid id, CancellationToken ct)
    {
        var node = await nodeIdentity.GetAsync(ct);
        await using var c = await runner.ConnectionFactory.OpenAsync(ct);
        var h = await c.QuerySingleOrDefaultAsync<HeaderRow>(new CommandDefinition(
            HeaderSql + " WHERE s.id = @id AND s.node_id = @nodeId", new { id, nodeId = node.Id }, cancellationToken: ct));
        if (h is null)
            return null;
        var blind = h.Status == Counting && StockCountRules.IsBlind(h.Kind, await BlindAsync(c, null, node, ct));
        var lines = (await c.QueryAsync<LineRow>(new CommandDefinition(
            """
            SELECT l.id AS Id, l.product_id AS ProductId, p.sku AS Sku, p.name AS Name, bu.code AS BaseUnitCode, u.code AS UnitCode,
                   l.entered_qty AS EnteredQty, l.expiry_date AS ExpiryDate, l.counted_qty AS CountedQty, l.system_qty AS SystemQty,
                   l.is_zeroed AS IsZeroed, l.counted_at AS CountedAt, cu.full_name AS CountedByName
            FROM stock_count_lines l
            JOIN products p ON p.id = l.product_id JOIN units bu ON bu.id = p.base_unit_id
            LEFT JOIN product_units pu ON pu.id = l.product_unit_id LEFT JOIN units u ON u.id = pu.unit_id
            JOIN users cu ON cu.id = l.counted_by
            WHERE l.stock_count_id = @id
            ORDER BY l.counted_at, p.name
            """, new { id }, cancellationToken: ct)))
            .Select(l => new StockCountLineDto(l.Id, l.ProductId, l.Sku, l.Name, l.BaseUnitCode, l.UnitCode, l.EnteredQty,
                l.ExpiryDate is { } e ? DateOnly.FromDateTime(e) : null, l.CountedQty, blind ? null : l.SystemQty, l.IsZeroed,
                Utc(l.CountedAt), l.CountedByName))
            .ToList();
        return new StockCountDto(h.Id, h.Number, h.LocationId, h.LocationCode, h.Scope, Categories(h.ScopeFilter), h.Status, Utc(h.StartedAt),
            h.SubmittedAt is { } s ? Utc(s) : null, h.Notes, h.CreatedByName, node.TimeZone, blind, lines, h.Decision, h.DecisionNotes, h.Kind);
    }

    private static async Task<Session> LockCountingAsync(MySqlConnection c, MySqlTransaction tx, NodeInfo node, Guid id, CancellationToken ct)
    {
        var session = await LoadSessionAsync(c, tx, node, id, ct, forUpdate: true);
        if (session.Status != Counting)
            throw ApiException.Conflict("count_submitted", "Stok opname ini sudah diajukan dan terkunci.");
        return session;
    }

    private static async Task<Session> LoadSessionAsync(MySqlConnection c, MySqlTransaction? tx, NodeInfo node, Guid id, CancellationToken ct, bool forUpdate)
    {
        var row = await c.QuerySingleOrDefaultAsync<(Guid Id, Guid LocationId, string Scope, string? ScopeFilter, string Status, string Kind)>(new CommandDefinition(
            $"SELECT id, location_id, scope, scope_filter, status, kind FROM stock_counts WHERE id = @id AND node_id = @nodeId {(forUpdate ? "FOR UPDATE" : "")}",
            new { id, nodeId = node.Id }, tx, cancellationToken: ct));
        if (row.Id == Guid.Empty)
            throw ApiException.NotFound("unknown_stock_count", $"Stok opname {id} tidak ada di node ini.");
        return new Session(row.Id, row.LocationId, row.Scope, Categories(row.ScopeFilter), row.Status, row.Kind);
    }

    private static async Task<bool> BlindAsync(MySqlConnection c, MySqlTransaction? tx, NodeInfo node, CancellationToken ct)
    {
        var json = await SettingsReader.GetJsonAsync(c, tx, BlindSetting, node.BranchId, ct);
        return json is null || !(json.Trim() is "false" or "0" or "\"false\"");      // missing = blind (the default)
    }

    private static void Check(string kind, string scope, bool history, bool pending)
    {
        try
        {
            StockCountRules.CheckNew(kind, scope, history, pending);
        }
        catch (StockCountException ex)
        {
            throw ApiException.Unprocessable(ex.Code, ex.Message);
        }
    }

    private static IReadOnlyList<Guid> Categories(string? filter)
    {
        if (string.IsNullOrEmpty(filter))
            return [];
        using var doc = JsonDocument.Parse(filter);
        return doc.RootElement.TryGetProperty("category_ids", out var ids)
            ? ids.EnumerateArray().Select(i => i.GetGuid()).ToList()
            : [];
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private const string HeaderSql =
        """
        SELECT s.id AS Id, s.number AS Number, s.location_id AS LocationId, l.code AS LocationCode, s.kind AS Kind, s.scope AS Scope,
               s.scope_filter AS ScopeFilter, s.status AS Status, s.started_at AS StartedAt, s.submitted_at AS SubmittedAt,
               s.notes AS Notes, u.full_name AS CreatedByName, a.decision AS Decision, a.notes AS DecisionNotes,
               (SELECT COUNT(*) FROM stock_count_lines x WHERE x.stock_count_id = s.id) AS LineCount
        FROM stock_counts s JOIN locations l ON l.id = s.location_id JOIN users u ON u.id = s.created_by
        LEFT JOIN stock_count_approvals a ON a.stock_count_id = s.id
        """;

    private sealed record Session(Guid Id, Guid LocationId, string Scope, IReadOnlyList<Guid> CategoryIds, string Status, string Kind);

    private sealed class HeaderRow
    {
        public Guid Id { get; init; }
        public string Number { get; init; } = "";
        public Guid LocationId { get; init; }
        public string LocationCode { get; init; } = "";
        public string Kind { get; init; } = StockCountRules.Regular;
        public string Scope { get; init; } = "";
        public string? ScopeFilter { get; init; }
        public string Status { get; init; } = "";
        public DateTime StartedAt { get; init; }
        public DateTime? SubmittedAt { get; init; }
        public string? Notes { get; init; }
        public string CreatedByName { get; init; } = "";
        public long LineCount { get; init; }
        public string? Decision { get; init; }
        public string? DecisionNotes { get; init; }
    }

    private sealed class LineRow
    {
        public Guid Id { get; init; }
        public Guid ProductId { get; init; }
        public string Sku { get; init; } = "";
        public string Name { get; init; } = "";
        public string BaseUnitCode { get; init; } = "";
        public string? UnitCode { get; init; }
        public decimal? EnteredQty { get; init; }
        public DateTime? ExpiryDate { get; init; }
        public decimal CountedQty { get; init; }
        public decimal SystemQty { get; init; }
        public bool IsZeroed { get; init; }
        public DateTime CountedAt { get; init; }
        public string CountedByName { get; init; } = "";
    }

    private sealed class UnitRow
    {
        public Guid ProductId { get; init; }
        public decimal Conversion { get; init; }
        public string UnitCode { get; init; } = "";
        public bool AllowDecimal { get; init; }
        public bool TrackExpiry { get; init; }
        public Guid? CategoryId { get; init; }
        public Guid? ParentCategoryId { get; init; }
    }

    private sealed class ExistingRow
    {
        public Guid Id { get; init; }
        public decimal CountedQty { get; init; }
        public decimal SystemQty { get; init; }
        public DateTime CountedAt { get; init; }
    }

    private sealed class UncountedRow
    {
        public Guid ProductId { get; init; }
        public string Sku { get; init; } = "";
        public string Name { get; init; } = "";
        public DateTime ExpiryKey { get; init; }
        public string BaseUnitCode { get; init; } = "";
        public decimal SystemQty { get; init; }

        public DateOnly? Expiry => StockExpiryKey.FromKey(DateOnly.FromDateTime(ExpiryKey));
    }
}
