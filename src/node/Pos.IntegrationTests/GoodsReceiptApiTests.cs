using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Pos.IntegrationTests.Infrastructure;
using Pos.NodeService.Sync;
using Pos.Shared.Auth;
using Pos.Shared.Sync;

namespace Pos.IntegrationTests;

/// <summary>
/// Terima Barang (Tugas 15b): against a SENT PO of this node pulled from HQ — partial receipts, one row per expiry,
/// damaged goods to the DAMAGED location, over-receipt warnings, products outside the PO refused, closed POs refused,
/// idempotent client ids, stock ledger + outbox in one transaction, list/detail, the Kartu Stok, permissions.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class GoodsReceiptApiTests(DatabaseFixture db) : IAsyncLifetime
{
    private NodeServiceFactory _factory = null!;
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        if (TestDatabase.IsConfigured)
        {
            _factory = new NodeServiceFactory(db);
            _client = _factory.CreateClient();
        }
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
            await _factory.DisposeAsync();
    }

    private async Task<(Guid Id, string Token)> UserAsync(params string[] permissions)
    {
        var name = "gr" + Guid.NewGuid().ToString("N")[..12];
        var id = await db.CreateUserAsync(name, "secret-1", roles: [(JsonSerializer.Serialize(permissions), (Guid?)db.NodeId)]);
        return (id, db.TokenFor(id, name, permissions));
    }

    private Task<(Guid Id, string Token)> ReceiverAsync() => UserAsync(Permissions.GoodsReceive);

    private async Task<T> ScalarAsync<T>(string sql, object? args = null)
    {
        await using var c = await db.Factory.OpenAsync();
        return await c.ExecuteScalarAsync<T>(sql, args) ?? throw new InvalidOperationException("No value.");
    }

    private async Task<Guid> DamagedLocationAsync() =>
        await ScalarAsync<Guid>("SELECT id FROM locations WHERE node_id = @NodeId AND type = 'DAMAGED' ORDER BY code LIMIT 1", new { db.NodeId });

    private sealed record Po(Guid Id, string Number, Guid Supplier, IReadOnlyList<Guid> Lines);

    /// <summary>A PO as HQ sends it (status, lines without price) for this node: [product unit, qty] per line.</summary>
    private async Task<Po> PoAsync(string status, params (Guid ProductId, Guid ProductUnitId, decimal Qty)[] lines)
    {
        var supplier = Guid.CreateVersion7();
        var id = Guid.CreateVersion7();
        var number = "HQ-PO-" + id.ToString("N")[..12].ToUpperInvariant();
        var lineIds = lines.Select(_ => Guid.CreateVersion7()).ToList();
        await using var c = await db.Factory.OpenAsync();
        await c.ExecuteAsync("INSERT INTO contacts (id, code, is_supplier, name) VALUES (@supplier, @code, 1, @name)",
            new { supplier, code = "S" + supplier.ToString("N")[..16], name = "PT Pemasok " + number });
        await c.ExecuteAsync(
            """
            INSERT INTO purchase_orders (id, number, supplier_id, target_node_id, order_date, status, sent_at, created_by)
            VALUES (@id, @number, @supplier, @NodeId, '2026-12-01', @status, '2026-12-01 02:00:00', @AdminId)
            """, new { id, number, supplier, db.NodeId, status, db.Seed.AdminId });
        for (var i = 0; i < lines.Length; i++)
        {
            await c.ExecuteAsync(
                """
                INSERT INTO purchase_order_lines (id, purchase_order_id, line_no, product_id, product_unit_id, qty, conversion)
                SELECT @line, @id, @no, pu.product_id, pu.id, @qty, pu.conversion FROM product_units pu WHERE pu.id = @unit
                """, new { line = lineIds[i], id, no = i + 1, qty = lines[i].Qty, unit = lines[i].ProductUnitId });
        }
        return new Po(id, number, supplier, lineIds);
    }

    private static object Row(Guid line, decimal good, decimal damaged, DateOnly? expiry, Guid location) =>
        new { PurchaseOrderLineId = line, GoodQty = good, DamagedQty = damaged, ExpiryDate = expiry, LocationId = location };

    private static object Body(Guid id, Po po, params object[] rows) =>
        new { Id = id, PurchaseOrderId = po.Id, Lines = rows, SupplierDocNo = "SJ-001", Notes = "kardus penyok" };

    private async Task<decimal> StockAsync(Guid product, Guid location) =>
        await ScalarAsync<decimal>("SELECT COALESCE(SUM(base_qty), 0) FROM stock_balances WHERE product_id = @product AND location_id = @location",
            new { product, location });

    [DatabaseFact]
    public async Task Receiving_part_of_a_po_posts_good_and_damaged_stock_per_expiry_and_writes_the_outbox()
    {
        var product = await db.CreateSellableProductAsync(5000m, trackExpiry: true);
        var po = await PoAsync("SENT", (product.ProductId, product.ProductUnitId, 10m));
        var (userId, token) = await ReceiverAsync();
        var damagedLocation = await DamagedLocationAsync();
        var e1 = new DateOnly(2027, 3, 31);
        var e2 = new DateOnly(2027, 6, 30);
        var id = Guid.CreateVersion7();

        var (status, body) = await _client.PostAsync("/api/v1/goods-receipts",
            Body(id, po, Row(po.Lines[0], 6m, 0m, e1, db.LocationA), Row(po.Lines[0], 2m, 1m, e2, db.LocationA)), token);

        Assert.Equal(HttpStatusCode.Created, status);
        var receipt = body.GetProperty("receipt");
        Assert.StartsWith("TK01-TB-", receipt.Str("number"));
        Assert.Equal((po.Number, "SJ-001"), (receipt.Str("purchase_order_number"), receipt.Str("supplier_doc_no")));
        Assert.Empty(body.GetProperty("warnings").EnumerateArray());
        var lines = receipt.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal((2m, 1m, "2027-06-30", "RUSAK"),
            (lines[1].Dec("qty"), lines[1].Dec("damaged_qty"), lines[1].Str("expiry_date"), lines[1].Str("damaged_location_code")));

        Assert.Equal(8m, await StockAsync(product.ProductId, db.LocationA));
        Assert.Equal(1m, await StockAsync(product.ProductId, damagedLocation));
        Assert.Equal(3, await ScalarAsync<int>("SELECT COUNT(*) FROM stock_ledger WHERE doc_type = 'GOODS_RECEIPT' AND doc_id = @id", new { id }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM sync_outbox WHERE doc_type = 'GOODS_RECEIPT' AND doc_id = @id", new { id }));
        Assert.Equal(userId, await ScalarAsync<Guid>("SELECT created_by FROM goods_receipts WHERE id = @id", new { id }));

        // The PO stays open with 1 left (6 + 2 + 1 damaged received).
        var (_, order) = await _client.GetAsync($"/api/v1/purchase-orders/{po.Id}", token);
        var line = order.GetProperty("lines")[0];
        Assert.Equal((9m, 1m), (line.Dec("received_qty"), line.Dec("remaining_qty")));
        Assert.Equal(db.LocationA, order.GetProperty("default_location_id").GetGuid());      // a store: DISPLAY
        Assert.Equal(damagedLocation, order.GetProperty("damaged_location_id").GetGuid());
        Assert.Contains(product.Barcode, line.GetProperty("barcodes").EnumerateArray().Select(b => b.GetString()));
        var (_, open) = await _client.GetAsync($"/api/v1/purchase-orders/open?q={po.Number}", token);
        Assert.Equal(1, Assert.Single(open.EnumerateArray()).GetProperty("open_line_count").GetInt32());

        // The node's payload for HQ: rows as stored (shared contract fixture for the HQ test).
        await using var c = await db.Factory.OpenAsync();
        var payload = await DocumentSnapshot.ReadAsync(c, null, SyncDocTypes.GoodsReceipt, id, default);
        Assert.Equal(["goods_receipts", "goods_receipt_lines", "stock_ledger"],
            payload["tables"]!.AsArray().Select(t => t!["table"]!.GetValue<string>()));
        CheckFixture(payload, new JsonObject
        {
            ["node"] = db.NodeId.ToString(), ["location"] = db.LocationA.ToString(), ["damaged_location"] = damagedLocation.ToString(),
            ["product"] = product.ProductId.ToString(), ["product_unit"] = product.ProductUnitId.ToString(), ["purchase_order"] = po.Id.ToString(),
            ["purchase_order_line"] = po.Lines[0].ToString(), ["supplier"] = po.Supplier.ToString(), ["user"] = userId.ToString(),
        });
    }

    /// <summary>
    /// docs/fixtures/goods-receipt-push.json: a real GOODS_RECEIPT payload of the node, pushed by the HQ test (ids remapped
    /// through "refs"). POS_UPDATE_FIXTURES=1 rewrites it; otherwise the tables and columns must still match.
    /// </summary>
    private static void CheckFixture(JsonObject payload, JsonObject refs)
    {
        var path = Path.Combine(RepoRoot(), "docs", "fixtures", "goods-receipt-push.json");
        if (Environment.GetEnvironmentVariable("POS_UPDATE_FIXTURES") == "1" || !File.Exists(path))
        {
            var fixture = new JsonObject { ["doc_type"] = SyncDocTypes.GoodsReceipt, ["refs"] = refs, ["payload"] = payload.DeepClone() };
            File.WriteAllText(path, fixture.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n");
            return;
        }
        static IEnumerable<string> Shape(JsonNode payload) => payload["tables"]!.AsArray().SelectMany(t =>
            t!["rows"]!.AsArray().First()!.AsObject().Select(p => $"{t["table"]}.{p.Key}")).Order();
        var stored = JsonNode.Parse(File.ReadAllText(path))!["payload"]!;
        Assert.Equal(Shape(stored), Shape(payload));
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "database", "migrations")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }

    [DatabaseFact]
    public async Task More_than_the_po_expects_is_saved_with_a_warning_and_a_complete_po_leaves_the_open_list()
    {
        var product = await db.CreateSellableProductAsync(1000m);
        var po = await PoAsync("SENT", (product.ProductId, product.ProductUnitId, 5m));
        var (_, token) = await ReceiverAsync();

        var (status, body) = await _client.PostAsync("/api/v1/goods-receipts",
            Body(Guid.CreateVersion7(), po, Row(po.Lines[0], 7m, 0m, null, db.LocationA)), token);

        Assert.Equal(HttpStatusCode.Created, status);
        var warning = Assert.Single(body.GetProperty("warnings").EnumerateArray());
        Assert.Equal((5m, 7m, 2m), (warning.Dec("remaining_qty"), warning.Dec("receiving_qty"), warning.Dec("excess_qty")));
        var (_, open) = await _client.GetAsync($"/api/v1/purchase-orders/open?q={po.Number}", token);
        Assert.Empty(open.EnumerateArray());
    }

    [DatabaseFact]
    public async Task Products_outside_the_po_closed_pos_and_missing_expiry_are_refused()
    {
        var product = await db.CreateSellableProductAsync(1000m, trackExpiry: true);
        var other = await db.CreateSellableProductAsync(1000m);
        var po = await PoAsync("SENT", (product.ProductId, product.ProductUnitId, 5m));
        var otherPo = await PoAsync("SENT", (other.ProductId, other.ProductUnitId, 5m));
        var closed = await PoAsync("CLOSED", (other.ProductId, other.ProductUnitId, 5m));
        var (_, token) = await ReceiverAsync();

        var (s1, b1) = await _client.PostAsync("/api/v1/goods-receipts",
            Body(Guid.CreateVersion7(), po, Row(otherPo.Lines[0], 1m, 0m, null, db.LocationA)), token);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "not_in_po"), (s1, b1.Str("code")));

        var (s2, b2) = await _client.PostAsync("/api/v1/goods-receipts",
            Body(Guid.CreateVersion7(), po, Row(po.Lines[0], 1m, 0m, null, db.LocationA)), token);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "expiry_required"), (s2, b2.Str("code")));

        var (s3, b3) = await _client.PostAsync("/api/v1/goods-receipts",
            Body(Guid.CreateVersion7(), closed, Row(closed.Lines[0], 1m, 0m, null, db.LocationA)), token);
        Assert.Equal((HttpStatusCode.Conflict, "po_not_open"), (s3, b3.Str("code")));

        var (s4, b4) = await _client.PostAsync("/api/v1/goods-receipts",
            Body(Guid.CreateVersion7(), otherPo, Row(otherPo.Lines[0], 1m, 0m, null, await DamagedLocationAsync())), token);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "unknown_location"), (s4, b4.Str("code")));

        var (_, open) = await _client.GetAsync($"/api/v1/purchase-orders/open?q={closed.Number}", token);
        Assert.Empty(open.EnumerateArray());
        Assert.Equal(0, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM goods_receipts WHERE purchase_order_id IN @ids", new { ids = new[] { po.Id, closed.Id, otherPo.Id } }));
    }

    [DatabaseFact]
    public async Task The_same_client_id_is_stored_once()
    {
        var product = await db.CreateSellableProductAsync(1000m);
        var po = await PoAsync("SENT", (product.ProductId, product.ProductUnitId, 5m));
        var (_, token) = await ReceiverAsync();
        var id = Guid.CreateVersion7();
        var body = Body(id, po, Row(po.Lines[0], 2m, 0m, null, db.LocationA));

        var (first, a) = await _client.PostAsync("/api/v1/goods-receipts", body, token);
        var (second, b) = await _client.PostAsync("/api/v1/goods-receipts", body, token);

        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.OK), (first, second));
        Assert.Equal(a.GetProperty("receipt").Str("number"), b.GetProperty("receipt").Str("number"));
        Assert.True(b.GetProperty("replayed").GetBoolean());
        Assert.Equal(2m, await StockAsync(product.ProductId, db.LocationA) - 0m);
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM sync_outbox WHERE doc_id = @id", new { id }));
    }

    [DatabaseFact]
    public async Task Receipts_are_listed_shown_in_detail_and_on_the_stock_card()
    {
        var product = await db.CreateSellableProductAsync(1000m);
        var po = await PoAsync("SENT", (product.ProductId, product.ProductUnitId, 5m));
        var (_, token) = await ReceiverAsync();
        var id = Guid.CreateVersion7();
        var (_, created) = await _client.PostAsync("/api/v1/goods-receipts", Body(id, po, Row(po.Lines[0], 3m, 0m, null, db.LocationA)), token);
        var number = created.GetProperty("receipt").Str("number");

        var (status, list) = await _client.GetAsync($"/api/v1/goods-receipts?q={po.Number}", token);
        Assert.Equal(HttpStatusCode.OK, status);
        var row = Assert.Single(list.EnumerateArray());
        Assert.Equal((number, 1), (row.Str("number"), row.GetProperty("line_count").GetInt32()));

        var (_, detail) = await _client.GetAsync($"/api/v1/goods-receipts/{id}", token);
        Assert.Equal("TOKO DEV", detail.GetProperty("receipt").Str("store_name"));

        var (_, card) = await _client.GetAsync($"/api/v1/stock/card?product_id={product.ProductId}&location_id={db.LocationA}",
            (await UserAsync(Permissions.StockView)).Token);
        Assert.Contains(card.GetProperty("rows").EnumerateArray(),
            r => r.Str("doc_label") == "Terima Barang" && r.Str("doc_number") == number && r.Dec("qty_in") == 3m);
    }

    [DatabaseFact]
    public async Task Receiving_needs_goods_receive()
    {
        var (_, viewer) = await UserAsync(Permissions.StockView, Permissions.StockTransfer);
        var (status, _) = await _client.GetAsync("/api/v1/purchase-orders/open", viewer);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        var (post, _) = await _client.PostAsync("/api/v1/goods-receipts", new { Id = Guid.CreateVersion7(), PurchaseOrderId = Guid.CreateVersion7() }, viewer);
        Assert.Equal(HttpStatusCode.Forbidden, post);
    }
}
