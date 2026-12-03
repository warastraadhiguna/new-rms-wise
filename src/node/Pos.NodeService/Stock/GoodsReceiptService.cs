using Dapper;
using MySqlConnector;
using Pos.NodeService.Api;
using Pos.NodeService.Data;
using Pos.NodeService.Documents;
using Pos.NodeService.Nodes;
using Pos.NodeService.Sales;
using Pos.NodeService.Sync;
using Pos.Shared.Documents;
using Pos.Shared.Purchasing;
using Pos.Shared.Stock;
using Pos.Shared.Sync;
using Pos.Shared.Time;

namespace Pos.NodeService.Stock;

/// <summary>An open PO of this node in the "Terima Barang" search.</summary>
public sealed record OpenPurchaseOrderDto(
    Guid Id, string Number, string SupplierName, DateOnly OrderDate, DateOnly? ExpectedDate, int LineCount, int OpenLineCount);

/// <param name="ReceivedQty">Good + damaged of earlier receipts at this node, in the PO unit.</param>
/// <param name="Barcodes">Every barcode of the product (any unit): a scan selects this line.</param>
public sealed record PurchaseOrderLineForReceiptDto(
    Guid Id, int LineNo, Guid ProductId, string Sku, string Name, Guid ProductUnitId, string UnitCode, decimal Qty, decimal Conversion,
    decimal ReceivedQty, decimal RemainingQty, bool TrackExpiry, bool AllowDecimal, IReadOnlyList<string> Barcodes);

public sealed record ReceiptLocationDto(Guid Id, string Code, string Name, string Type);

/// <param name="DefaultLocationId">STORAGE at a warehouse, DISPLAY at a store (the first such location), else the first one.</param>
/// <param name="DamagedLocationId">Where damaged goods go; null when the node has no DAMAGED location.</param>
public sealed record PurchaseOrderForReceiptDto(
    Guid Id, string Number, string Status, Guid SupplierId, string SupplierName, DateOnly OrderDate, DateOnly? ExpectedDate, string? Notes,
    IReadOnlyList<PurchaseOrderLineForReceiptDto> Lines, IReadOnlyList<ReceiptLocationDto> Locations, Guid? DefaultLocationId,
    Guid? DamagedLocationId);

/// <summary>One entered row: quantities in the PO line's unit; one row per expiry date.</summary>
public sealed record GoodsReceiptLineRequest(Guid PurchaseOrderLineId, decimal GoodQty, decimal DamagedQty, DateOnly? ExpiryDate, Guid LocationId);

/// <param name="Id">UUID v7 created by the client; sending it again returns the stored receipt.</param>
/// <param name="SupplierDocNo">No surat jalan of the supplier.</param>
public sealed record CreateGoodsReceiptRequest(
    Guid Id, Guid PurchaseOrderId, IReadOnlyList<GoodsReceiptLineRequest>? Lines, string? SupplierDocNo = null, string? Notes = null);

public sealed record GoodsReceiptLineDto(
    int LineNo, Guid? PurchaseOrderLineId, Guid ProductId, string Sku, string Name, string UnitCode, decimal Qty, decimal DamagedQty,
    decimal BaseQty, decimal DamagedBaseQty, DateOnly? ExpiryDate, Guid LocationId, string LocationCode, string? DamagedLocationCode);

/// <param name="ReceivedAt">UTC.</param>
public sealed record GoodsReceiptDto(
    Guid Id, Guid NodeId, string Number, Guid? PurchaseOrderId, string? PurchaseOrderNumber, string? SupplierName, string? SupplierDocNo,
    DateTime ReceivedAt, string TimeZone, string? Notes, Guid CreatedBy, string CreatedByName, IReadOnlyList<GoodsReceiptLineDto> Lines,
    ReceiptTextDto? Receipt);

/// <param name="Warnings">PO lines that received more than they still expected (saved anyway).</param>
public sealed record GoodsReceiptResult(GoodsReceiptDto Receipt, bool Replayed, IReadOnlyList<ReceiptWarning> Warnings);

/// <param name="ReceivedAt">UTC.</param>
public sealed record GoodsReceiptSummaryDto(
    Guid Id, string Number, DateTime ReceivedAt, string? PurchaseOrderNumber, string? SupplierName, string? SupplierDocNo,
    string CreatedByName, int LineCount, decimal DamagedBaseQty, string TimeZone);

/// <summary>
/// "Terima Barang" (goods.receive): receives goods against a SENT PO of this node. Good quantities go to the chosen
/// location, damaged ones to the node's DAMAGED location (both count as received); one row per expiry date. More than
/// the PO still expects is a warning; products outside the PO are refused. Saved with number TB, GOODS_RECEIPT stock
/// ledger rows and an outbox row in one transaction; the id comes from the client (idempotent).
/// </summary>
public sealed class GoodsReceiptService(TransactionRunner runner, NodeIdentity nodeIdentity, TimeProvider clock)
{
    public const string Sent = "SENT";

    /// <summary>SENT POs of this node with something left to receive, searched by PO number or supplier.</summary>
    public async Task<IReadOnlyList<OpenPurchaseOrderDto>> OpenOrdersAsync(string? q, CancellationToken ct = default)
    {
        var node = await nodeIdentity.GetAsync(ct);
        await using var c = await runner.ConnectionFactory.OpenAsync(ct);
        var rows = await c.QueryAsync<OpenRow>(new CommandDefinition(
            """
            SELECT o.id AS Id, o.number AS Number, s.name AS SupplierName, o.order_date AS OrderDate, o.expected_date AS ExpectedDate,
                   COUNT(*) AS LineCount,
                   SUM(COALESCE(r.received, 0) < l.qty * l.conversion) AS OpenLineCount
            FROM purchase_orders o
            JOIN contacts s ON s.id = o.supplier_id
            JOIN purchase_order_lines l ON l.purchase_order_id = o.id
            LEFT JOIN (SELECT purchase_order_line_id, SUM(base_qty + damaged_base_qty) AS received
                       FROM goods_receipt_lines GROUP BY purchase_order_line_id) r ON r.purchase_order_line_id = l.id
            WHERE o.target_node_id = @nodeId AND o.status = @Sent
              AND (@q = '' OR o.number LIKE @like OR s.name LIKE @like)
            GROUP BY o.id, o.number, s.name, o.order_date, o.expected_date
            HAVING OpenLineCount > 0
            ORDER BY o.order_date, o.number
            LIMIT 200
            """, new { nodeId = node.Id, Sent, q = q?.Trim() ?? "", like = $"%{q?.Trim()}%" }, cancellationToken: ct));
        return rows.Select(r => new OpenPurchaseOrderDto(r.Id, r.Number, r.SupplierName, DateOnly.FromDateTime(r.OrderDate),
            r.ExpectedDate is { } e ? DateOnly.FromDateTime(e) : null, (int)r.LineCount, (int)r.OpenLineCount)).ToList();
    }

    /// <summary>A PO of this node with what was received so far, its locations and the barcodes for scanning.</summary>
    public async Task<PurchaseOrderForReceiptDto> GetOrderAsync(Guid id, CancellationToken ct = default)
    {
        var node = await nodeIdentity.GetAsync(ct);
        await using var c = await runner.ConnectionFactory.OpenAsync(ct);
        var order = await LoadOrderAsync(c, null, node, id, ct);
        var lines = await LoadOrderLinesAsync(c, null, id, ct);
        var barcodes = (await c.QueryAsync<(Guid ProductId, string Barcode)>(new CommandDefinition(
            """
            SELECT pu.product_id, b.barcode FROM product_barcodes b JOIN product_units pu ON pu.id = b.product_unit_id
            WHERE pu.product_id IN @products AND b.deleted_at IS NULL AND pu.deleted_at IS NULL
            ORDER BY b.barcode
            """, new { products = lines.Select(l => l.ProductId).Distinct().ToList() }, cancellationToken: ct)))
            .ToLookup(b => b.ProductId, b => b.Barcode);
        var locations = await LocationsAsync(c, null, node, ct);
        var nodeType = await c.ExecuteScalarAsync<string>(new CommandDefinition(
            "SELECT type FROM nodes WHERE id = @Id", new { node.Id }, cancellationToken: ct));
        var preferred = nodeType == "WAREHOUSE" ? "STORAGE" : "DISPLAY";
        var receivable = locations.Where(l => l.Type != LocationTransferService.DamagedLocationType).ToList();

        return new PurchaseOrderForReceiptDto(order.Id, order.Number, order.Status, order.SupplierId, order.SupplierName,
            DateOnly.FromDateTime(order.OrderDate), order.ExpectedDate is { } e ? DateOnly.FromDateTime(e) : null, order.Notes,
            lines.Select(l => new PurchaseOrderLineForReceiptDto(l.Id, l.LineNo, l.ProductId, l.Sku, l.Name, l.ProductUnitId, l.UnitCode,
                l.Qty, l.Conversion, GoodsReceiptRules.ReceivedQty(l.State), GoodsReceiptRules.RemainingQty(l.State), l.TrackExpiry,
                l.AllowDecimal, barcodes[l.ProductId].ToList())).ToList(),
            locations,
            (receivable.FirstOrDefault(l => l.Type == preferred) ?? receivable.FirstOrDefault())?.Id,
            locations.FirstOrDefault(l => l.Type == LocationTransferService.DamagedLocationType)?.Id);
    }

    public async Task<GoodsReceiptResult> CreateAsync(CreateGoodsReceiptRequest request, Guid userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Id.Version != 7)
            throw ApiException.Unprocessable("invalid_id", "The id must be a UUID v7 generated by the client.");
        if (request.Lines is not { Count: > 0 })
            throw ApiException.Unprocessable("no_lines", "Isi minimal satu barang yang diterima.");

        var node = await nodeIdentity.GetAsync(ct);
        if (await TryLoadAsync(request.Id, ct) is { } stored)
            return new GoodsReceiptResult(stored, Replayed: true, []);

        try
        {
            return await runner.RunAsync((c, tx, token) => CreateWithinAsync(c, tx, node, request, userId, token), "Goods receipt", ct);
        }
        catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
        {
            // The same id was saved concurrently; the other request won and this one rolled back.
            var winner = await TryLoadAsync(request.Id, ct);
            if (winner is not null)
                return new GoodsReceiptResult(winner, Replayed: true, []);
            throw;
        }
    }

    private async Task<GoodsReceiptResult> CreateWithinAsync(
        MySqlConnection c, MySqlTransaction tx, NodeInfo node, CreateGoodsReceiptRequest request, Guid userId, CancellationToken ct)
    {
        // The PO row is locked: HQ's close/cancel arrives through the pull, and two receipts never read stale "received".
        var order = await LoadOrderAsync(c, tx, node, request.PurchaseOrderId, ct, forUpdate: true);
        if (order.Status != Sent)
            throw ApiException.Conflict("po_not_open", $"PO {order.Number} sudah ditutup atau dibatalkan pusat.");

        var locations = await LocationsAsync(c, tx, node, ct);
        var damaged = locations.FirstOrDefault(l => l.Type == LocationTransferService.DamagedLocationType);
        foreach (var line in request.Lines!)
        {
            var location = locations.FirstOrDefault(l => l.Id == line.LocationId);
            if (location is null || location.Type == LocationTransferService.DamagedLocationType)
                throw ApiException.Unprocessable("unknown_location", "Lokasi tujuan harus lokasi node ini (bukan lokasi rusak).");
        }

        var lines = await LoadOrderLinesAsync(c, tx, order.Id, ct);
        ReceiptPlan plan;
        try
        {
            plan = GoodsReceiptRules.Plan(lines.Select(l => l.State).ToList(),
                request.Lines!.Select(l => new ReceiptEntry(l.PurchaseOrderLineId, l.GoodQty, l.DamagedQty, l.ExpiryDate, l.LocationId)).ToList());
        }
        catch (GoodsReceiptException ex)
        {
            throw ApiException.Unprocessable(ex.Code, ex.Message);
        }
        if (plan.Lines.Any(l => l.DamagedBaseQty > 0) && damaged is null)
            throw ApiException.Unprocessable("no_damaged_location", $"Node {node.Code} belum punya lokasi barang rusak (DAMAGED).");

        var now = clock.GetUtcNow().UtcDateTime;
        var lineIds = plan.Lines.Select(_ => Guid.CreateVersion7()).ToList();
        var movements = new List<StockMovement>();
        for (var i = 0; i < plan.Lines.Count; i++)
        {
            var p = plan.Lines[i];
            if (p.BaseQty > 0)
                movements.Add(new StockMovement(new StockDocumentLine(node.Id, p.LocationId, p.ProductId, StockDocTypes.GoodsReceipt,
                    request.Id, lineIds[i], now), StockDirection.In, p.BaseQty, p.ExpiryDate));
            if (p.DamagedBaseQty > 0)
                movements.Add(new StockMovement(new StockDocumentLine(node.Id, damaged!.Id, p.ProductId, StockDocTypes.GoodsReceipt,
                    request.Id, lineIds[i], now), StockDirection.In, p.DamagedBaseQty, p.ExpiryDate));
        }

        var number = await DocumentNumbering.NextAsync(c, tx, node, DocumentTypes.GoodsReceipt, now, ct);
        await c.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO goods_receipts (id, node_id, number, source, purchase_order_id, supplier_id, supplier_doc_no, received_at, notes, created_by)
            VALUES (@Id, @nodeId, @number, 'SUPPLIER', @orderId, @supplierId, @docNo, @now, @notes, @userId)
            """,
            new
            {
                request.Id, nodeId = node.Id, number, orderId = order.Id, supplierId = order.SupplierId, now, userId,
                docNo = string.IsNullOrWhiteSpace(request.SupplierDocNo) ? null : request.SupplierDocNo.Trim(),
                notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            }, tx, cancellationToken: ct));
        await c.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO goods_receipt_lines (id, goods_receipt_id, line_no, purchase_order_line_id, product_id, product_unit_id, location_id,
                                             expiry_date, qty, conversion, base_qty, damaged_base_qty, damaged_location_id)
            VALUES (@Id, @ReceiptId, @LineNo, @PurchaseOrderLineId, @ProductId, @ProductUnitId, @LocationId, @ExpiryDate, @Qty, @Conversion,
                    @BaseQty, @DamagedBaseQty, @DamagedLocationId)
            """,
            plan.Lines.Select((p, i) => new
            {
                Id = lineIds[i], ReceiptId = request.Id, p.LineNo, p.PurchaseOrderLineId, p.ProductId, p.ProductUnitId, p.LocationId,
                ExpiryDate = p.ExpiryDate is { } e ? e.ToDateTime(TimeOnly.MinValue) : (DateTime?)null, p.Qty, p.Conversion, p.BaseQty,
                p.DamagedBaseQty, DamagedLocationId = p.DamagedBaseQty > 0 ? damaged!.Id : (Guid?)null,
            }).ToList(), tx, cancellationToken: ct));
        await StockPostingService.PostWithinAsync(c, tx, movements, ct);
        await OutboxWriter.WriteAsync(c, tx, SyncDocTypes.GoodsReceipt, request.Id, 1, ct);

        var receipt = await LoadAsync(c, tx, request.Id, ct)
            ?? throw new InvalidOperationException($"Goods receipt {request.Id} was not found after insert.");
        return new GoodsReceiptResult(receipt, Replayed: false, plan.Warnings);
    }

    /// <summary>Daftar Terima Barang: this node's receipts in branch dates from..to (newest first), searched by number/PO/supplier.</summary>
    public async Task<IReadOnlyList<GoodsReceiptSummaryDto>> ListAsync(DateOnly from, DateOnly to, string? q, CancellationToken ct = default)
    {
        if (to < from)
            throw ApiException.Unprocessable("invalid_range", "The end date is before the start date.");
        var node = await nodeIdentity.GetAsync(ct);
        var (fromUtc, toUtc) = BranchClock.DayRangeUtc(from, to, TimeZoneInfo.FindSystemTimeZoneById(node.TimeZone));
        await using var c = await runner.ConnectionFactory.OpenAsync(ct);
        var term = q?.Trim() ?? "";
        var rows = await c.QueryAsync<SummaryRow>(new CommandDefinition(
            """
            SELECT r.id AS Id, r.number AS Number, r.received_at AS ReceivedAt, o.number AS PurchaseOrderNumber, s.name AS SupplierName,
                   r.supplier_doc_no AS SupplierDocNo, u.full_name AS CreatedByName,
                   (SELECT COUNT(*) FROM goods_receipt_lines x WHERE x.goods_receipt_id = r.id) AS LineCount,
                   (SELECT COALESCE(SUM(x.damaged_base_qty), 0) FROM goods_receipt_lines x WHERE x.goods_receipt_id = r.id) AS DamagedBaseQty
            FROM goods_receipts r
            JOIN users u ON u.id = r.created_by
            LEFT JOIN purchase_orders o ON o.id = r.purchase_order_id
            LEFT JOIN contacts s ON s.id = r.supplier_id
            WHERE r.node_id = @nodeId AND r.received_at >= @fromUtc AND r.received_at < @toUtc
              AND (@term = '' OR r.number LIKE @like OR o.number LIKE @like OR s.name LIKE @like OR r.supplier_doc_no LIKE @like)
            ORDER BY r.received_at DESC, r.number DESC
            """, new { nodeId = node.Id, fromUtc, toUtc, term, like = $"%{term}%" }, cancellationToken: ct));
        return rows.Select(r => new GoodsReceiptSummaryDto(r.Id, r.Number, DateTime.SpecifyKind(r.ReceivedAt, DateTimeKind.Utc),
            r.PurchaseOrderNumber, r.SupplierName, r.SupplierDocNo, r.CreatedByName, (int)r.LineCount, r.DamagedBaseQty, node.TimeZone)).ToList();
    }

    public async Task<GoodsReceiptDto> GetAsync(Guid id, CancellationToken ct = default) =>
        await TryLoadAsync(id, ct) ?? throw ApiException.NotFound("unknown_goods_receipt", $"Goods receipt {id} does not exist at this node.");

    private async Task<GoodsReceiptDto?> TryLoadAsync(Guid id, CancellationToken ct)
    {
        await using var c = await runner.ConnectionFactory.OpenAsync(ct);
        return await LoadAsync(c, null, id, ct);
    }

    private static async Task<GoodsReceiptDto?> LoadAsync(MySqlConnection c, MySqlTransaction? tx, Guid id, CancellationToken ct)
    {
        var h = await c.QuerySingleOrDefaultAsync<HeaderRow>(new CommandDefinition(
            """
            SELECT r.id AS Id, r.node_id AS NodeId, r.number AS Number, r.purchase_order_id AS PurchaseOrderId, o.number AS PurchaseOrderNumber,
                   s.name AS SupplierName, r.supplier_doc_no AS SupplierDocNo, r.received_at AS ReceivedAt, b.timezone AS TimeZone,
                   r.notes AS Notes, r.created_by AS CreatedBy, u.full_name AS CreatedByName, n.branch_id AS BranchId, n.name AS NodeName
            FROM goods_receipts r
            JOIN nodes n ON n.id = r.node_id
            JOIN branches b ON b.id = n.branch_id
            JOIN users u ON u.id = r.created_by
            LEFT JOIN purchase_orders o ON o.id = r.purchase_order_id
            LEFT JOIN contacts s ON s.id = r.supplier_id
            WHERE r.id = @id
            """, new { id }, tx, cancellationToken: ct));
        if (h is null)
            return null;

        var lines = (await c.QueryAsync<ReceiptLineRow>(new CommandDefinition(
            """
            SELECT l.line_no AS LineNo, l.purchase_order_line_id AS PurchaseOrderLineId, l.product_id AS ProductId, p.sku AS Sku, p.name AS Name,
                   u.code AS UnitCode, l.qty AS Qty, l.conversion AS Conversion, l.base_qty AS BaseQty, l.damaged_base_qty AS DamagedBaseQty,
                   l.expiry_date AS ExpiryDate, l.location_id AS LocationId, loc.code AS LocationCode, dl.code AS DamagedLocationCode
            FROM goods_receipt_lines l
            JOIN products p ON p.id = l.product_id
            JOIN product_units pu ON pu.id = l.product_unit_id
            JOIN units u ON u.id = pu.unit_id
            JOIN locations loc ON loc.id = l.location_id
            LEFT JOIN locations dl ON dl.id = l.damaged_location_id
            WHERE l.goods_receipt_id = @id
            ORDER BY l.line_no
            """, new { id }, tx, cancellationToken: ct)))
            .Select(l => new GoodsReceiptLineDto(l.LineNo, l.PurchaseOrderLineId, l.ProductId, l.Sku, l.Name, l.UnitCode, l.Qty,
                l.Conversion == 0 ? 0 : l.DamagedBaseQty / l.Conversion, l.BaseQty, l.DamagedBaseQty,
                l.ExpiryDate is { } e ? DateOnly.FromDateTime(e) : null, l.LocationId, l.LocationCode, l.DamagedLocationCode))
            .ToList();
        var receipt = await SaleDetailService.LoadReceiptTextAsync(c, h.BranchId, h.NodeName, ct, tx);

        return new GoodsReceiptDto(h.Id, h.NodeId, h.Number, h.PurchaseOrderId, h.PurchaseOrderNumber, h.SupplierName, h.SupplierDocNo,
            DateTime.SpecifyKind(h.ReceivedAt, DateTimeKind.Utc), h.TimeZone, h.Notes, h.CreatedBy, h.CreatedByName, lines, receipt);
    }

    private static async Task<OrderRow> LoadOrderAsync(
        MySqlConnection c, MySqlTransaction? tx, NodeInfo node, Guid id, CancellationToken ct, bool forUpdate = false)
    {
        var order = await c.QuerySingleOrDefaultAsync<OrderRow>(new CommandDefinition(
            $"""
            SELECT o.id AS Id, o.number AS Number, o.status AS Status, o.supplier_id AS SupplierId, s.name AS SupplierName,
                   o.order_date AS OrderDate, o.expected_date AS ExpectedDate, o.notes AS Notes
            FROM purchase_orders o JOIN contacts s ON s.id = o.supplier_id
            WHERE o.id = @id AND o.target_node_id = @nodeId
            {(forUpdate ? "FOR UPDATE" : "")}
            """, new { id, nodeId = node.Id }, tx, cancellationToken: ct));
        return order ?? throw ApiException.NotFound("unknown_purchase_order", $"PO {id} tidak ada untuk node {node.Code}.");
    }

    private static async Task<IReadOnlyList<OrderLineRow>> LoadOrderLinesAsync(MySqlConnection c, MySqlTransaction? tx, Guid orderId, CancellationToken ct) =>
        (await c.QueryAsync<OrderLineRow>(new CommandDefinition(
            """
            SELECT l.id AS Id, l.line_no AS LineNo, l.product_id AS ProductId, p.sku AS Sku, p.name AS Name, l.product_unit_id AS ProductUnitId,
                   u.code AS UnitCode, l.qty AS Qty, l.conversion AS Conversion, p.track_expiry AS TrackExpiry, u.allow_decimal AS AllowDecimal,
                   COALESCE((SELECT SUM(g.base_qty + g.damaged_base_qty) FROM goods_receipt_lines g WHERE g.purchase_order_line_id = l.id), 0)
                       AS ReceivedBaseQty
            FROM purchase_order_lines l
            JOIN products p ON p.id = l.product_id
            JOIN product_units pu ON pu.id = l.product_unit_id
            JOIN units u ON u.id = pu.unit_id
            WHERE l.purchase_order_id = @orderId
            ORDER BY l.line_no
            """, new { orderId }, tx, cancellationToken: ct))).ToList();

    private static async Task<IReadOnlyList<ReceiptLocationDto>> LocationsAsync(MySqlConnection c, MySqlTransaction? tx, NodeInfo node, CancellationToken ct) =>
        (await c.QueryAsync<ReceiptLocationDto>(new CommandDefinition(
            """
            SELECT id AS Id, code AS Code, name AS Name, type AS Type FROM locations
            WHERE node_id = @Id AND deleted_at IS NULL AND is_active = 1
            ORDER BY code
            """, new { node.Id }, tx, cancellationToken: ct))).ToList();

    private sealed class OpenRow
    {
        public Guid Id { get; init; }
        public string Number { get; init; } = "";
        public string SupplierName { get; init; } = "";
        public DateTime OrderDate { get; init; }
        public DateTime? ExpectedDate { get; init; }
        public long LineCount { get; init; }
        public decimal OpenLineCount { get; init; }
    }

    private sealed class OrderRow
    {
        public Guid Id { get; init; }
        public string Number { get; init; } = "";
        public string Status { get; init; } = "";
        public Guid SupplierId { get; init; }
        public string SupplierName { get; init; } = "";
        public DateTime OrderDate { get; init; }
        public DateTime? ExpectedDate { get; init; }
        public string? Notes { get; init; }
    }

    private sealed class OrderLineRow
    {
        public Guid Id { get; init; }
        public int LineNo { get; init; }
        public Guid ProductId { get; init; }
        public string Sku { get; init; } = "";
        public string Name { get; init; } = "";
        public Guid ProductUnitId { get; init; }
        public string UnitCode { get; init; } = "";
        public decimal Qty { get; init; }
        public decimal Conversion { get; init; }
        public bool TrackExpiry { get; init; }
        public bool AllowDecimal { get; init; }
        public decimal ReceivedBaseQty { get; init; }

        public PurchaseOrderLineState State =>
            new(Id, ProductId, ProductUnitId, UnitCode, Qty, Conversion, ReceivedBaseQty, TrackExpiry, AllowDecimal);
    }

    private sealed class HeaderRow
    {
        public Guid Id { get; init; }
        public Guid NodeId { get; init; }
        public string Number { get; init; } = "";
        public Guid? PurchaseOrderId { get; init; }
        public string? PurchaseOrderNumber { get; init; }
        public string? SupplierName { get; init; }
        public string? SupplierDocNo { get; init; }
        public DateTime ReceivedAt { get; init; }
        public string TimeZone { get; init; } = "";
        public string? Notes { get; init; }
        public Guid CreatedBy { get; init; }
        public string CreatedByName { get; init; } = "";
        public Guid BranchId { get; init; }
        public string NodeName { get; init; } = "";
    }

    private sealed class ReceiptLineRow
    {
        public int LineNo { get; init; }
        public Guid? PurchaseOrderLineId { get; init; }
        public Guid ProductId { get; init; }
        public string Sku { get; init; } = "";
        public string Name { get; init; } = "";
        public string UnitCode { get; init; } = "";
        public decimal Qty { get; init; }
        public decimal Conversion { get; init; }
        public decimal BaseQty { get; init; }
        public decimal DamagedBaseQty { get; init; }
        public DateTime? ExpiryDate { get; init; }
        public Guid LocationId { get; init; }
        public string LocationCode { get; init; } = "";
        public string? DamagedLocationCode { get; init; }
    }

    private sealed class SummaryRow
    {
        public Guid Id { get; init; }
        public string Number { get; init; } = "";
        public DateTime ReceivedAt { get; init; }
        public string? PurchaseOrderNumber { get; init; }
        public string? SupplierName { get; init; }
        public string? SupplierDocNo { get; init; }
        public string CreatedByName { get; init; } = "";
        public long LineCount { get; init; }
        public decimal DamagedBaseQty { get; init; }
    }
}
