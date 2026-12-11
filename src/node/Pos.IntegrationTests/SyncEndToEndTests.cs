using System.Net;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Pos.IntegrationTests.Infrastructure;
using Pos.NodeService.Sync;
using Pos.Shared.Sync;

namespace Pos.IntegrationTests;

/// <summary>
/// Tugas 13b: the Node Service sync agent against an HQ that answers with the real JSON contract (FakeHq on a local
/// port): master data from HQ lands at the node and takes effect at once, the node's documents reach HQ, a connection
/// lost in the middle of a batch is resent without duplicates, the node keeps selling without internet and catches up.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class SyncEndToEndTests(DatabaseFixture db) : IAsyncLifetime
{
    private FakeHq _hq = null!;
    private NodeServiceFactory _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        if (!TestDatabase.IsConfigured)
            return;
        // HQ's versions continue after what this node already has (earlier tests may have pulled).
        await using (var c = await db.Factory.OpenAsync())
            _hq = await FakeHq.StartAsync(long.TryParse(await c.ExecuteScalarAsync<string?>(
                "SELECT state_value FROM sync_state WHERE state_key = 'master.version'"), out var v) ? v : 0);
        _factory = new NodeServiceFactory(db, settings: new Dictionary<string, string?>
        {
            ["Sync:HqUrl"] = _hq.Url,
            ["Sync:PushBatchSize"] = "50",
        });
        new SyncTokenStore(Path.Combine(Path.GetDirectoryName(db.KeyPath)!, "sync-token.dat")).Save(FakeHq.Token);
        _client = _factory.CreateClient();
        await Agent.RunOnceAsync(CancellationToken.None);         // send what earlier tests left in the outbox
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
            await _factory.DisposeAsync();
        if (_hq is not null)
            await _hq.DisposeAsync();
    }

    private SyncAgent Agent => _factory.Services.GetRequiredService<SyncAgent>();

    private async Task<T> ScalarAsync<T>(string sql, object? args = null)
    {
        await using var c = await db.Factory.OpenAsync();
        return await c.ExecuteScalarAsync<T>(sql, args) ?? throw new InvalidOperationException("No value.");
    }

    /// <summary>A product as HQ sends it: unit, product, base unit, barcode and a global price.</summary>
    private (Guid Product, Guid ProductUnit, Guid Barcode, string Code) AddHqProduct(decimal price)
    {
        var code = "HQ" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        var unit = Guid.CreateVersion7();
        var product = Guid.CreateVersion7();
        var productUnit = Guid.CreateVersion7();
        var barcode = Guid.CreateVersion7();
        _hq.AddChange("units", new JsonObject { ["id"] = unit.ToString(), ["code"] = code, ["name"] = "Satuan HQ", ["allow_decimal"] = 0, ["deleted_at"] = null });
        _hq.AddChange("products", new JsonObject
        {
            ["id"] = product.ToString(), ["sku"] = code, ["name"] = "Barang dari HQ " + code, ["base_unit_id"] = unit.ToString(),
            ["status"] = "ACTIVE", ["track_expiry"] = 0, ["allow_qty_multiplier"] = 1, ["deleted_at"] = null, ["a_column_only_hq_knows"] = "x",
        });
        _hq.AddChange("product_units", new JsonObject
        {
            ["id"] = productUnit.ToString(), ["product_id"] = product.ToString(), ["unit_id"] = unit.ToString(), ["conversion"] = "1.0000",
            ["is_default_sale"] = 1, ["is_default_purchase"] = 1, ["deleted_at"] = null,
        });
        _hq.AddChange("product_barcodes", new JsonObject { ["id"] = barcode.ToString(), ["product_unit_id"] = productUnit.ToString(), ["barcode"] = code, ["deleted_at"] = null });
        AddHqPrice(productUnit, price, DateTime.UtcNow.AddDays(-1));
        return (product, productUnit, barcode, code);
    }

    private void AddHqPrice(Guid productUnit, decimal price, DateTime effectiveFrom) =>
        _hq.AddChange("prices", new JsonObject
        {
            ["id"] = Guid.CreateVersion7().ToString(), ["product_unit_id"] = productUnit.ToString(), ["branch_id"] = null,
            ["price"] = price.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture), ["min_qty"] = "1.0000",
            ["effective_from"] = effectiveFrom.ToString("yyyy-MM-dd HH:mm:ss.fff"), ["created_by"] = db.Seed.AdminId.ToString(), ["deleted_at"] = null,
        });

    private async Task<decimal?> SearchPriceAsync(string code)
    {
        var (status, found) = await _client.GetAsync($"/api/v1/products/search?q={code}", db.CashierToken());
        Assert.Equal(HttpStatusCode.OK, status);
        return found.GetArrayLength() == 0 ? null : found[0].Dec("price");
    }

    private async Task<(Guid Device, Guid Shift)> OpenShiftAsync()
    {
        var device = await db.CreateDeviceAsync();
        var (status, shift) = await _client.PostAsync("/api/v1/shifts/open", new { OpeningCash = 0m }, db.CashierToken(), device);
        Assert.Equal(HttpStatusCode.Created, status);
        return (device, shift.Id());
    }

    private async Task<Guid> SellAsync(Guid device, Guid productUnit, decimal amount)
    {
        var id = Guid.CreateVersion7();
        var (status, _) = await _client.PostAsync("/api/v1/sales", new
        {
            Id = id,
            Lines = new[] { new { ProductUnitId = productUnit, Qty = 1m } },
            Payments = new[] { new { Method = "CASH", Amount = amount } },
        }, db.CashierToken(), device);
        Assert.Equal(HttpStatusCode.Created, status);
        return id;
    }

    private Task<int> PendingAsync(params Guid[] docIds) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM sync_outbox WHERE doc_id IN @docIds AND sent_at IS NULL", new { docIds });

    [DatabaseFact]
    public async Task Master_data_from_hq_reaches_the_node_and_takes_effect_without_a_restart()
    {
        var item = AddHqProduct(5000m);
        await Agent.RunOnceAsync(CancellationToken.None);
        Assert.Equal(5000m, await SearchPriceAsync(item.Code));
        Assert.Equal("ACTIVE", await ScalarAsync<string>("SELECT status FROM products WHERE id = @Product", new { item.Product }));

        // A new price from HQ: the next search uses it (same running service).
        AddHqPrice(item.ProductUnit, 6500m, DateTime.UtcNow.AddMinutes(-1));
        // A setting from HQ: the status bar limit changes.
        _hq.AddChange("settings", new JsonObject
        {
            ["id"] = Guid.CreateVersion7().ToString(), ["branch_id"] = db.BranchId.ToString(), ["setting_key"] = SyncStatusService.AlertMinutesSetting,
            ["setting_value"] = "45", ["deleted_at"] = null,
        });
        await Agent.RunOnceAsync(CancellationToken.None);
        Assert.Equal(6500m, await SearchPriceAsync(item.Code));
        var (_, status) = await _client.GetAsync("/api/v1/sync/status", db.CashierToken());
        Assert.Equal(45, status.GetProperty("alert_minutes").GetInt32());

        // HQ removes the barcode (soft delete): the node no longer finds the product by it.
        _hq.AddChange("product_barcodes", new JsonObject
        {
            ["id"] = item.Barcode.ToString(), ["product_unit_id"] = item.ProductUnit.ToString(), ["barcode"] = item.Code,
            ["deleted_at"] = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff"),
        });
        await Agent.RunOnceAsync(CancellationToken.None);
        Assert.NotNull(await ScalarAsync<DateTime?>("SELECT deleted_at FROM product_barcodes WHERE id = @Barcode", new { item.Barcode }));

        // The cursor is HQ's last version; pulling again brings nothing new.
        Assert.Equal(await Agent.MasterVersionAsync(default), _hq.Heartbeats.Last()["master_version"]!.GetValue<long>());
    }

    /// <summary>A supplier and a SENT purchase order of this node as HQ pulls them: lines without unit_price.</summary>
    private (Guid Order, Guid Line) AddHqPurchaseOrder(Guid product, Guid productUnit, string status = "SENT")
    {
        var supplier = Guid.CreateVersion7();
        var order = Guid.CreateVersion7();
        var line = Guid.CreateVersion7();
        _hq.AddChange("contacts", new JsonObject
        {
            ["id"] = supplier.ToString(), ["code"] = "S" + Guid.NewGuid().ToString("N")[..10], ["name"] = "Supplier HQ",
            ["is_supplier"] = 1, ["is_customer"] = 0, ["is_active"] = 1, ["deleted_at"] = null,
        });
        _hq.AddChange("purchase_orders", new JsonObject
        {
            ["id"] = order.ToString(), ["number"] = "HQ-PO-" + Guid.NewGuid().ToString("N")[..12], ["supplier_id"] = supplier.ToString(),
            ["sales_rep_id"] = null, ["target_node_id"] = db.NodeId.ToString(), ["order_date"] = "2026-12-01", ["expected_date"] = null,
            ["status"] = status, ["sent_at"] = "2026-12-01 02:00:00.000", ["sent_by"] = db.Seed.AdminId.ToString(), ["closed_at"] = null,
            ["closed_by"] = null, ["close_reason"] = null, ["notes"] = null, ["created_by"] = db.Seed.AdminId.ToString(),
            ["created_at"] = "2026-12-01 01:00:00.000", ["updated_at"] = "2026-12-01 02:00:00.000",
        });
        _hq.AddChange("purchase_order_lines", new JsonObject
        {
            ["id"] = line.ToString(), ["purchase_order_id"] = order.ToString(), ["line_no"] = 1, ["product_id"] = product.ToString(),
            ["product_unit_id"] = productUnit.ToString(), ["qty"] = "10.0000", ["conversion"] = "1.0000",
        });
        return (order, line);
    }

    [DatabaseFact]
    public async Task A_sent_purchase_order_reaches_its_node_without_the_purchase_price()
    {
        var item = AddHqProduct(4000m);
        var po = AddHqPurchaseOrder(item.Product, item.ProductUnit);

        await Agent.RunOnceAsync(CancellationToken.None);

        Assert.Equal("SENT", await ScalarAsync<string>("SELECT status FROM purchase_orders WHERE id = @Order", new { po.Order }));
        Assert.Equal(10m, await ScalarAsync<decimal>("SELECT qty FROM purchase_order_lines WHERE id = @Line", new { po.Line }));
        Assert.Equal(0m, await ScalarAsync<decimal>("SELECT unit_price FROM purchase_order_lines WHERE id = @Line", new { po.Line }));
    }

    [DatabaseFact]
    public async Task A_po_from_hq_is_received_in_part_the_receipt_goes_up_and_a_po_closed_by_hq_is_no_longer_open()
    {
        var item = AddHqProduct(4000m);
        var po = AddHqPurchaseOrder(item.Product, item.ProductUnit);
        await Agent.RunOnceAsync(CancellationToken.None);
        var name = "gr" + Guid.NewGuid().ToString("N")[..12];
        var userId = await db.CreateUserAsync(name, "secret-1", roles: [("[\"goods.receive\"]", (Guid?)db.NodeId)]);
        var token = db.TokenFor(userId, name, [Pos.Shared.Auth.Permissions.GoodsReceive]);
        var receiptId = Guid.CreateVersion7();

        var (status, _) = await _client.PostAsync("/api/v1/goods-receipts", new
        {
            Id = receiptId, PurchaseOrderId = po.Order,
            Lines = new[] { new { PurchaseOrderLineId = po.Line, GoodQty = 4m, DamagedQty = 0m, ExpiryDate = (DateOnly?)null, LocationId = db.LocationA } },
        }, token);
        Assert.Equal(HttpStatusCode.Created, status);
        await Agent.RunOnceAsync(CancellationToken.None);

        var line = _hq.Row(receiptId.ToString(), "goods_receipt_lines")!;
        Assert.Equal(po.Line.ToString(), line["purchase_order_line_id"]!.GetValue<string>());
        Assert.Equal("4.0000", line["base_qty"]!.GetValue<string>());
        Assert.NotNull(_hq.Row(receiptId.ToString(), "stock_ledger"));
        Assert.Equal(0, await PendingAsync(receiptId));

        // HQ closes the rest: the node pulls it, the PO is no longer open, receiving against it is refused.
        _hq.AddChange("purchase_orders", new JsonObject
        {
            ["id"] = po.Order.ToString(), ["status"] = "CLOSED", ["closed_at"] = "2026-12-03 03:00:00.000", ["close_reason"] = "Sisa tidak dikirim",
        });
        await Agent.RunOnceAsync(CancellationToken.None);
        var (_, open) = await _client.GetAsync("/api/v1/purchase-orders/open", token);
        Assert.DoesNotContain(open.EnumerateArray(), o => o.GetProperty("id").GetGuid() == po.Order);
        var (refused, body) = await _client.PostAsync("/api/v1/goods-receipts", new
        {
            Id = Guid.CreateVersion7(), PurchaseOrderId = po.Order,
            Lines = new[] { new { PurchaseOrderLineId = po.Line, GoodQty = 1m, DamagedQty = 0m, ExpiryDate = (DateOnly?)null, LocationId = db.LocationA } },
        }, token);
        Assert.Equal((HttpStatusCode.Conflict, "po_not_open"), (refused, body.Str("code")));
    }

    private async Task<(Guid Count, string Token)> CountAndSubmitAsync(Guid productUnit, decimal counted, Func<Task>? between = null)
    {
        var name = "so" + Guid.NewGuid().ToString("N")[..12];
        var user = await db.CreateUserAsync(name, "secret-1", roles: [("[\"stock.count\"]", (Guid?)db.NodeId)]);
        var token = db.TokenFor(user, name, [Pos.Shared.Auth.Permissions.StockCount]);
        var count = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsync("/api/v1/stock-counts",
            new { Id = count, LocationId = db.LocationA, Scope = "PARTIAL" }, token)).Status);
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsync($"/api/v1/stock-counts/{count}/lines",
            new { ProductUnitId = productUnit, Qty = counted, Mode = "NEW" }, token)).Status);
        if (between is not null)
            await between();
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsync($"/api/v1/stock-counts/{count}/submit", new { }, token)).Status);
        return (count, token);
    }

    private void AddApproval(Guid count, string decision) =>
        _hq.AddChange("stock_count_approvals", new JsonObject
        {
            ["id"] = Guid.CreateVersion7().ToString(), ["stock_count_id"] = count.ToString(), ["decision"] = decision,
            ["notes"] = decision == "REJECTED" ? "Hitung ulang" : null, ["decided_by"] = db.Seed.AdminId.ToString(),
            ["decided_at"] = "2026-12-04 03:00:00.000",
        });

    private Task<decimal> DisplayStockAsync(Guid product) =>
        ScalarAsync<decimal>("SELECT COALESCE(SUM(base_qty), 0) FROM stock_balances WHERE location_id = @LocationA AND product_id = @product",
            new { db.LocationA, product });

    [DatabaseFact]
    public async Task An_approved_count_adjusts_by_counted_minus_system_so_sales_after_counting_stay_sold()
    {
        var product = await db.CreateSellableProductAsync(1000m, stock: [(null, 10m)]);
        var (device, _) = await OpenShiftAsync();

        // Counted 8 while the system had 10; then 1 is sold before the count is submitted.
        var (count, _) = await CountAndSubmitAsync(product.ProductUnitId, 8m, () => SellAsync(device, product.ProductUnitId, 1000m));
        Assert.Equal(9m, await DisplayStockAsync(product.ProductId));
        await Agent.RunOnceAsync(CancellationToken.None);
        Assert.NotNull(_hq.Row(count.ToString(), "stock_count_lines"));        // the count reached HQ

        AddApproval(count, "APPROVED");
        await Agent.RunOnceAsync(CancellationToken.None);
        await Agent.RunOnceAsync(CancellationToken.None);                       // a second cycle changes nothing

        Assert.Equal(7m, await DisplayStockAsync(product.ProductId));           // 8 counted − 1 sold after counting
        var adjustment = await ScalarAsync<Guid>("SELECT id FROM stock_adjustments WHERE stock_count_id = @count", new { count });
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM stock_adjustments WHERE stock_count_id = @count", new { count }));
        Assert.Equal(-2m, await ScalarAsync<decimal>("SELECT base_qty FROM stock_adjustment_lines WHERE stock_adjustment_id = @adjustment", new { adjustment }));
        Assert.Equal("Selisih stok opname", await ScalarAsync<string>(
            "SELECT r.name FROM stock_adjustments a JOIN reasons r ON r.id = a.reason_id WHERE a.id = @adjustment", new { adjustment }));
        Assert.NotNull(_hq.Row(adjustment.ToString(), "stock_ledger"));          // pushed to HQ
    }

    [DatabaseFact]
    public async Task A_rejected_count_changes_no_stock_and_a_new_count_can_start()
    {
        var product = await db.CreateSellableProductAsync(1000m, stock: [(null, 10m)]);
        var (count, token) = await CountAndSubmitAsync(product.ProductUnitId, 4m);
        await Agent.RunOnceAsync(CancellationToken.None);
        AddApproval(count, "REJECTED");
        await Agent.RunOnceAsync(CancellationToken.None);

        Assert.Equal(10m, await DisplayStockAsync(product.ProductId));
        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM stock_adjustments WHERE stock_count_id = @count", new { count }));
        Assert.Equal("REJECTED", await ScalarAsync<string>("SELECT decision FROM stock_count_approvals WHERE stock_count_id = @count", new { count }));
        var (_, list) = await _client.GetAsync("/api/v1/stock-counts", token);
        var row = list.EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == count);
        Assert.Equal(("REJECTED", "Hitung ulang"), (row.Str("decision"), row.Str("decision_notes")));
        var (status, _) = await _client.PostAsync("/api/v1/stock-counts",
            new { Id = Guid.CreateVersion7(), LocationId = db.LocationA, Scope = "PARTIAL" }, token);
        Assert.Equal(HttpStatusCode.OK, status);
    }

    [DatabaseFact]
    public async Task Pull_pages_are_applied_until_hq_has_nothing_newer()
    {
        _factory.Services.GetRequiredService<SyncOptions>().PullLimit = 2;
        var items = Enumerable.Range(0, 3).Select(_ => AddHqProduct(1000m)).ToList();    // 15 rows → 8 pages of 2

        await Agent.RunOnceAsync(CancellationToken.None);

        foreach (var item in items)
            Assert.Equal(1000m, await SearchPriceAsync(item.Code));
    }

    [DatabaseFact]
    public async Task Sales_of_the_node_reach_hq_with_their_rows_in_outbox_order()
    {
        var item = AddHqProduct(4000m);
        await Agent.RunOnceAsync(CancellationToken.None);
        var (device, shift) = await OpenShiftAsync();
        var sale = await SellAsync(device, item.ProductUnit, 4000m);

        await Agent.RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, await PendingAsync(shift, sale));
        var sales = _hq.Row(sale.ToString(), "sales");
        Assert.NotNull(sales);
        Assert.Equal("4000.0000", sales!["total"]!.GetValue<string>());
        Assert.Equal(db.Seed.NodeId.ToString(), _hq.Documents[sale.ToString()]["payload"]!["node_id"]!.GetValue<string>());
        Assert.Null(_hq.Row(shift.ToString(), "devices"));                        // HQ owns devices (18b): never sent
        Assert.Equal(device.ToString(), _hq.Row(shift.ToString(), "cashier_shifts")!["device_id"]!.GetValue<string>());
        var answers = _hq.Answers.Select(a => a.DocId).ToList();
        Assert.True(answers.IndexOf(shift.ToString()) < answers.IndexOf(sale.ToString()), "the shift goes before its sale");
        Assert.NotEmpty(_hq.Heartbeats);
        Assert.Equal(0, _hq.Heartbeats.Last()["pending_outbox"]!.GetValue<int>());
    }

    [DatabaseFact]
    public async Task A_connection_lost_in_the_middle_of_a_batch_is_resent_without_duplicates()
    {
        var item = AddHqProduct(3000m);
        await Agent.RunOnceAsync(CancellationToken.None);
        var (device, shift) = await OpenShiftAsync();
        var sales = new[] { await SellAsync(device, item.ProductUnit, 3000m), await SellAsync(device, item.ProductUnit, 3000m) };

        _hq.DropPushAfterDocuments = 2;                              // HQ stores the shift and the first sale, then the line drops
        await Assert.ThrowsAsync<SyncUnavailableException>(() => Agent.RunOnceAsync(CancellationToken.None));
        Assert.Equal(3, await PendingAsync([shift, .. sales]));        // no answer came: nothing is marked as sent
        Assert.Equal("offline", _factory.Services.GetRequiredService<SyncStatus>().Current.State);

        await Agent.RunOnceAsync(CancellationToken.None);            // resend: HQ already has two of them

        Assert.Equal(0, await PendingAsync([shift, .. sales]));
        var answers = _hq.Answers.Where(a => a.DocId == shift.ToString() || sales.Select(s => s.ToString()).Contains(a.DocId)).ToList();
        Assert.Equal(["accepted", "accepted", "duplicate", "duplicate", "accepted"], answers.Select(a => a.Status));
        Assert.All(sales, s => Assert.True(_hq.Documents.ContainsKey(s.ToString())));
    }

    [DatabaseFact]
    public async Task Without_internet_the_node_keeps_selling_and_catches_up_later()
    {
        var item = AddHqProduct(2500m);
        await Agent.RunOnceAsync(CancellationToken.None);
        _hq.Offline = true;

        var (device, shift) = await OpenShiftAsync();                // selling needs no HQ
        var sale = await SellAsync(device, item.ProductUnit, 2500m);
        await Assert.ThrowsAsync<SyncUnavailableException>(() => Agent.RunOnceAsync(CancellationToken.None));
        AddHqPrice(item.ProductUnit, 2700m, DateTime.UtcNow.AddMinutes(-1));     // HQ changes a price meanwhile

        var (_, health) = await _client.GetAsync("/health", token: null);
        Assert.Equal("offline", health.GetProperty("sync").Str("state"));
        Assert.True(health.GetProperty("sync").GetProperty("pending_outbox").GetInt32() >= 2);

        _hq.Offline = false;
        await Agent.RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, await PendingAsync(shift, sale));
        Assert.True(_hq.Documents.ContainsKey(sale.ToString()));
        Assert.Equal(2700m, await SearchPriceAsync(item.Code));
        var (_, status) = await _client.GetAsync("/api/v1/sync/status", db.CashierToken());
        Assert.Equal("ok", status.Str("state"));
        Assert.StartsWith("Sinkron: baru saja · ", status.Str("text"));
        Assert.False(status.GetProperty("is_alert").GetBoolean());
    }

    [DatabaseFact]
    public async Task Refused_documents_wait_for_a_retry_or_are_parked_and_never_block_the_others()
    {
        var item = AddHqProduct(1500m);
        await Agent.RunOnceAsync(CancellationToken.None);
        var (device, shift) = await OpenShiftAsync();
        var later = await SellAsync(device, item.ProductUnit, 1500m);
        var never = await SellAsync(device, item.ProductUnit, 1500m);
        var fine = await SellAsync(device, item.ProductUnit, 1500m);
        _hq.Reject[later.ToString()] = ("missing_reference", true);
        _hq.Reject[never.ToString()] = ("foreign_node", false);

        await Agent.RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, await PendingAsync(shift, fine));
        Assert.NotNull(await ScalarAsync<DateTime?>("SELECT next_attempt_at FROM sync_outbox WHERE doc_id = @later", new { later }));
        Assert.NotNull(await ScalarAsync<DateTime?>("SELECT failed_at FROM sync_outbox WHERE doc_id = @never", new { never }));
        Assert.Contains("foreign_node", await ScalarAsync<string>("SELECT last_error FROM sync_outbox WHERE doc_id = @never", new { never }));

        // The retry waits: the next cycle does not send it again at once.
        var pushes = _hq.Answers.Count(a => a.DocId == later.ToString());
        await Agent.RunOnceAsync(CancellationToken.None);
        Assert.Equal(pushes, _hq.Answers.Count(a => a.DocId == later.ToString()));

        var (_, status) = await _client.GetAsync("/api/v1/sync/status", db.CashierToken());
        Assert.True(status.GetProperty("failed_outbox").GetInt32() >= 1);
        Assert.Contains("gagal", status.Str("text"));
        Assert.True(status.GetProperty("is_alert").GetBoolean());

        // Clean up for the other tests: the parked one is not pending anyway; let the retry through.
        _hq.Reject.Clear();
        await using var c = await db.Factory.OpenAsync();
        await c.ExecuteAsync("UPDATE sync_outbox SET next_attempt_at = NULL, failed_at = NULL WHERE doc_id IN @ids", new { ids = new[] { later, never } });
        await Agent.RunOnceAsync(CancellationToken.None);
        Assert.Equal(0, await PendingAsync(later, never));
    }

    [DatabaseFact]
    public async Task Admins_see_refused_documents_with_hq_s_reason_and_send_them_again()
    {
        var item = AddHqProduct(1200m);
        await Agent.RunOnceAsync(CancellationToken.None);
        var (device, _) = await OpenShiftAsync();
        var refused = await SellAsync(device, item.ProductUnit, 1200m);
        var waiting = await SellAsync(device, item.ProductUnit, 1200m);
        _hq.Reject[refused.ToString()] = ("foreign_row", false);
        _hq.Reject[waiting.ToString()] = ("missing_reference", true);
        await Agent.RunOnceAsync(CancellationToken.None);
        var admin = db.TokenFor(db.Seed.AdminId, "admin", ["*"]);

        var (status, list) = await _client.GetAsync("/api/v1/sync/outbox/failed", admin);
        Assert.Equal(HttpStatusCode.OK, status);
        var rows = list.EnumerateArray().Where(r => r.Id("doc_id") == refused || r.Id("doc_id") == waiting).ToList();
        Assert.Equal(2, rows.Count);
        var parked = rows.Single(r => r.Id("doc_id") == refused);
        Assert.Equal("failed", parked.Str("status"));
        Assert.Equal("SALE", parked.Str("doc_type"));
        Assert.StartsWith("TK01-SL-", parked.Str("number"));
        Assert.Contains("foreign_row", parked.Str("last_error"));
        Assert.Equal("waiting", rows.Single(r => r.Id("doc_id") == waiting).Str("status"));

        // A cashier may not see or resend them.
        var (forbidden, _) = await _client.GetAsync("/api/v1/sync/outbox/failed", db.CashierToken());
        Assert.Equal(HttpStatusCode.Forbidden, forbidden);

        // Fixed at HQ, then "Kirim ulang": the next cycle sends it and HQ takes it. The row stays (sent).
        _hq.Reject.Clear();
        var outboxId = parked.GetProperty("outbox_id").GetInt64();
        var (resent, item2) = await _client.PostAsync($"/api/v1/sync/outbox/{outboxId}/resend", new { }, admin);
        Assert.Equal(HttpStatusCode.OK, resent);
        Assert.Equal("queued", item2.Str("status"));
        var (again, _) = await _client.PostAsync($"/api/v1/sync/outbox/{outboxId}/resend", new { }, admin);
        Assert.Equal(HttpStatusCode.NotFound, again);                    // not failed any more

        await Agent.RunOnceAsync(CancellationToken.None);
        Assert.Equal(0, await PendingAsync(refused));
        Assert.True(_hq.Documents.ContainsKey(refused.ToString()));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM sync_outbox WHERE doc_id = @refused", new { refused }));

        // Clean up the waiting one for the other tests.
        await using var c = await db.Factory.OpenAsync();
        await c.ExecuteAsync("UPDATE sync_outbox SET next_attempt_at = NULL WHERE doc_id = @waiting", new { waiting });
        await Agent.RunOnceAsync(CancellationToken.None);
    }

    [DatabaseFact]
    public async Task An_outbox_row_from_before_format_2_is_sent_as_a_snapshot()
    {
        var item = AddHqProduct(1000m);
        await Agent.RunOnceAsync(CancellationToken.None);
        var (device, _) = await OpenShiftAsync();
        var sale = await SellAsync(device, item.ProductUnit, 1000m);
        await using (var c = await db.Factory.OpenAsync())
            await c.ExecuteAsync("UPDATE sync_outbox SET payload = '{\"id\": \"old dto\", \"total\": \"1000.0000\"}' WHERE doc_id = @sale", new { sale });

        await Agent.RunOnceAsync(CancellationToken.None);

        Assert.Equal(2, _hq.Documents[sale.ToString()]["payload"]!["format"]!.GetValue<int>());
        Assert.Equal("1000.0000", _hq.Row(sale.ToString(), "sales")!["total"]!.GetValue<string>());
    }

    [DatabaseFact]
    public async Task A_revoked_token_stops_sync_and_says_so()
    {
        new SyncTokenStore(Path.Combine(Path.GetDirectoryName(db.KeyPath)!, "sync-token.dat")).Save("pos_this_token_was_revoked_at_hq");

        var error = await Assert.ThrowsAsync<SyncRefusedException>(() => Agent.RunOnceAsync(CancellationToken.None));

        Assert.Equal("invalid_token", error.Code);
        var (_, health) = await _client.GetAsync("/health", token: null);
        Assert.Equal("refused", health.GetProperty("sync").Str("state"));
    }

    [DatabaseFact]
    public async Task A_node_that_was_never_initialized_refuses_to_sell()
    {
        await using (var c = await db.Factory.OpenAsync())
            await c.ExecuteAsync("DELETE FROM sync_state WHERE state_key = @key", new { key = SyncState.Initialized });
        try
        {
            await using var factory = new NodeServiceFactory(db);
            using var client = factory.CreateClient();
            var device = await db.CreateDeviceAsync();
            var (status, problem) = await client.PostAsync("/api/v1/shifts/open", new { OpeningCash = 0m }, db.CashierToken(), device);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
            Assert.Equal("node_not_initialized", problem.Str("code"));

            var result = await factory.Services.GetRequiredService<NodeInitializer>().RunAsync(CancellationToken.None);
            Assert.False(result.Success);                                       // sync not configured in this host
        }
        finally
        {
            await using var c = await db.Factory.OpenAsync();
            await c.ExecuteAsync("INSERT IGNORE INTO sync_state (state_key, state_value) VALUES (@key, 'DEV_SEED')", new { key = SyncState.Initialized });
        }
    }

    [DatabaseFact]
    public async Task Init_from_hq_refuses_a_database_that_already_has_master_data()
    {
        await using (var c = await db.Factory.OpenAsync())
            await c.ExecuteAsync("DELETE FROM sync_state WHERE state_key = @key", new { key = SyncState.Initialized });
        try
        {
            var result = await _factory.Services.GetRequiredService<NodeInitializer>().RunAsync(CancellationToken.None);
            Assert.False(result.Success);
            Assert.Contains("not empty", result.Message);
        }
        finally
        {
            await using var c = await db.Factory.OpenAsync();
            await c.ExecuteAsync("INSERT IGNORE INTO sync_state (state_key, state_value) VALUES (@key, 'DEV_SEED')", new { key = SyncState.Initialized });
        }
    }
}
