using System.Net;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Pos.IntegrationTests.Infrastructure;
using Pos.NodeService.Stock;
using Pos.NodeService.Sync;
using Pos.Shared.Auth;
using Pos.Shared.Stock;
using Pos.Shared.Sync;

namespace Pos.IntegrationTests;

/// <summary>
/// Stok Opname (Tugas 16a): sessions on a location of their own, blind count, any unit to base units, one line per
/// expiry, Tambah/Ganti, system_qty taken when a line is counted (sales go on), several counters, PARTIAL by category,
/// FULL needs every product with stock counted or set to 0, submit locks and writes the outbox, Lembar Hitung.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class StockCountApiTests(DatabaseFixture db) : IAsyncLifetime
{
    private static int _locations;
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

    private async Task<(Guid Id, string Token)> CounterAsync(params string[] permissions)
    {
        permissions = permissions.Length == 0 ? [Permissions.StockCount] : permissions;
        var name = "so" + Guid.NewGuid().ToString("N")[..12];
        var id = await db.CreateUserAsync(name, "secret-1", roles: [(JsonSerializer.Serialize(permissions), (Guid?)db.NodeId)]);
        return (id, db.TokenFor(id, name, permissions));
    }

    private async Task<T> ScalarAsync<T>(string sql, object? args = null)
    {
        await using var c = await db.Factory.OpenAsync();
        return await c.ExecuteScalarAsync<T>(sql, args) ?? throw new InvalidOperationException("No value.");
    }

    /// <summary>A location of its own, so other tests' stock never shows up in a FULL count.</summary>
    private async Task<Guid> LocationAsync()
    {
        var id = Guid.CreateVersion7();
        await using var c = await db.Factory.OpenAsync();
        await c.ExecuteAsync("INSERT INTO locations (id, node_id, code, name, type) VALUES (@id, @NodeId, @code, 'Rak opname', 'STORAGE')",
            new { id, db.NodeId, code = "OP" + Interlocked.Increment(ref _locations).ToString("D4", System.Globalization.CultureInfo.InvariantCulture) });
        return id;
    }

    private async Task StockAsync(Guid location, Guid product, decimal qty, DateOnly? expiry = null)
    {
        var direction = qty >= 0 ? StockDirection.In : StockDirection.Out;
        await new StockPostingService(db.Factory).PostAsync([new StockMovement(
            new StockDocumentLine(db.NodeId, location, product, StockDocTypes.Adjustment, Guid.CreateVersion7(), Guid.CreateVersion7(), DateTime.UtcNow),
            direction, Math.Abs(qty), expiry)]);
    }

    private async Task<Guid> BoxUnitAsync(Guid product, decimal conversion)
    {
        var unit = await ScalarAsync<Guid>("SELECT id FROM units WHERE code = 'BOX'");
        var id = Guid.CreateVersion7();
        await using var c = await db.Factory.OpenAsync();
        await c.ExecuteAsync("INSERT INTO product_units (id, product_id, unit_id, conversion) VALUES (@id, @product, @unit, @conversion)",
            new { id, product, unit, conversion });
        return id;
    }

    private async Task<Guid> SessionAsync(string token, Guid location, string scope = "FULL", Guid[]? categories = null)
    {
        var id = Guid.CreateVersion7();
        var (status, body) = await _client.PostAsync("/api/v1/stock-counts",
            new { Id = id, LocationId = location, Scope = scope, CategoryIds = categories, Notes = "opname akhir bulan" }, token);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.StartsWith("TK01-SO-", body.Str("number"));
        return id;
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> CountAsync(string token, Guid session, Guid unit, decimal qty,
        DateOnly? expiry = null, string mode = "NEW") =>
        _client.PostAsync($"/api/v1/stock-counts/{session}/lines", new { ProductUnitId = unit, Qty = qty, ExpiryDate = expiry, Mode = mode }, token);

    [DatabaseFact]
    public async Task Counting_takes_the_system_stock_of_that_moment_and_a_second_scan_needs_tambah_or_ganti()
    {
        var location = await LocationAsync();
        var product = await db.CreateSellableProductAsync(1000m);
        await StockAsync(location, product.ProductId, 10m);
        var (_, token) = await CounterAsync();
        var session = await SessionAsync(token, location);

        var (status, line) = await CountAsync(token, session, product.ProductUnitId, 8m);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(8m, line.Dec("counted_qty"));
        Assert.Equal(JsonValueKind.Null, line.GetProperty("system_qty").ValueKind);                    // blind by default
        Assert.Equal(10m, await ScalarAsync<decimal>("SELECT system_qty FROM stock_count_lines WHERE stock_count_id = @session", new { session }));

        var (again, conflict) = await CountAsync(token, session, product.ProductUnitId, 2m);
        Assert.Equal((HttpStatusCode.Conflict, "already_counted", 8m), (again, conflict.Str("code"), conflict.Dec("counted_qty")));

        // A sale of 3 happens; "Tambah 2" keeps the first moment, "Ganti 6" takes the stock of now.
        await StockAsync(location, product.ProductId, -3m);
        var (_, added) = await CountAsync(token, session, product.ProductUnitId, 2m, mode: "ADD");
        Assert.Equal(10m, added.Dec("counted_qty"));
        Assert.Equal(10m, await ScalarAsync<decimal>("SELECT system_qty FROM stock_count_lines WHERE stock_count_id = @session", new { session }));
        var (_, replaced) = await CountAsync(token, session, product.ProductUnitId, 6m, mode: "REPLACE");
        Assert.Equal(6m, replaced.Dec("counted_qty"));
        Assert.Equal(7m, await ScalarAsync<decimal>("SELECT system_qty FROM stock_count_lines WHERE stock_count_id = @session", new { session }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM stock_count_lines WHERE stock_count_id = @session", new { session }));
    }

    [DatabaseFact]
    public async Task Any_unit_becomes_base_units_and_expiry_products_get_one_line_per_date_from_several_counters()
    {
        var location = await LocationAsync();
        var product = await db.CreateSellableProductAsync(1000m, trackExpiry: true);
        var box = await BoxUnitAsync(product.ProductId, 12m);
        var e1 = new DateOnly(2027, 3, 31);
        var e2 = new DateOnly(2027, 6, 30);
        await StockAsync(location, product.ProductId, 30m, e1);
        var (alice, aliceToken) = await CounterAsync();
        var (bob, bobToken) = await CounterAsync();
        var session = await SessionAsync(aliceToken, location);

        var (missing, error) = await CountAsync(aliceToken, session, box, 2m);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "expiry_required"), (missing, error.Str("code")));
        var (fraction, _) = await CountAsync(aliceToken, session, box, 1.5m, e1);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, fraction);

        await CountAsync(aliceToken, session, box, 2m, e1);                          // 24 PCS, system 30
        await CountAsync(bobToken, session, product.ProductUnitId, 5m, e2);          // another PC, system 0

        var lines = await (await db.Factory.OpenAsync()).QueryAsync<(DateTime Expiry, decimal Counted, decimal System, decimal Entered, Guid By)>(
            "SELECT expiry_date, counted_qty, system_qty, entered_qty, counted_by FROM stock_count_lines WHERE stock_count_id = @session ORDER BY expiry_date",
            new { session });
        Assert.Equal([(e1, 24m, 30m, 2m, alice), (e2, 5m, 0m, 5m, bob)],
            lines.Select(l => (DateOnly.FromDateTime(l.Expiry), l.Counted, l.System, l.Entered, l.By)));
    }

    [DatabaseFact]
    public async Task A_full_count_needs_every_product_with_stock_counted_or_set_to_zero_then_submit_locks_and_queues_it()
    {
        var location = await LocationAsync();
        var counted = await db.CreateSellableProductAsync(1000m);
        var forgotten = await db.CreateSellableProductAsync(1000m, trackExpiry: true);
        var empty = await db.CreateSellableProductAsync(1000m);
        await StockAsync(location, counted.ProductId, 4m);
        await StockAsync(location, forgotten.ProductId, 3m, new DateOnly(2027, 1, 31));
        await StockAsync(location, forgotten.ProductId, 2m, new DateOnly(2027, 2, 28));
        await StockAsync(location, empty.ProductId, 1m);
        await StockAsync(location, empty.ProductId, -1m);                            // a balance row at 0: nothing to decide
        var (userId, token) = await CounterAsync();
        var session = await SessionAsync(token, location);
        await CountAsync(token, session, counted.ProductUnitId, 4m);

        var (_, uncounted) = await _client.GetAsync($"/api/v1/stock-counts/{session}/uncounted", token);
        Assert.Equal(2, uncounted.GetArrayLength());                                 // one per expiry bucket
        Assert.All(uncounted.EnumerateArray(), i => Assert.Equal(forgotten.ProductId, i.GetProperty("product_id").GetGuid()));
        Assert.Equal(JsonValueKind.Null, uncounted[0].GetProperty("system_qty").ValueKind);   // blind

        var (refused, why) = await _client.PostAsync($"/api/v1/stock-counts/{session}/submit", new { }, token);
        Assert.Equal((HttpStatusCode.Conflict, "uncounted", 2), (refused, why.Str("code"), why.GetProperty("uncounted_count").GetInt32()));

        // "Anggap 0": one line per bucket with stock, counted 0.
        var (_, zeroed) = await _client.PostAsync($"/api/v1/stock-counts/{session}/zero", new
        {
            Buckets = new[] { new { forgotten.ProductId, ExpiryDate = (DateOnly?)new DateOnly(2027, 1, 31) },
                new { forgotten.ProductId, ExpiryDate = (DateOnly?)new DateOnly(2027, 2, 28) } },
        }, token);
        Assert.Equal(3, zeroed.GetProperty("lines").GetArrayLength());
        Assert.Equal(5m, await ScalarAsync<decimal>(
            "SELECT SUM(system_qty) FROM stock_count_lines WHERE stock_count_id = @session AND is_zeroed = 1", new { session }));

        var (ok, submitted) = await _client.PostAsync($"/api/v1/stock-counts/{session}/submit", new { }, token);
        Assert.Equal((HttpStatusCode.OK, "SUBMITTED"), (ok, submitted.Str("status")));
        Assert.Equal(4m, submitted.GetProperty("lines")[0].Dec("system_qty"));                            // visible once submitted
        Assert.Equal(userId, await ScalarAsync<Guid>("SELECT submitted_by FROM stock_counts WHERE id = @session", new { session }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM sync_outbox WHERE doc_type = 'STOCK_COUNT' AND doc_id = @session", new { session }));

        var (locked, lockedBody) = await CountAsync(token, session, empty.ProductUnitId, 1m);
        Assert.Equal((HttpStatusCode.Conflict, "count_submitted"), (locked, lockedBody.Str("code")));
        var (twice, _) = await _client.PostAsync($"/api/v1/stock-counts/{session}/submit", new { }, token);
        Assert.Equal(HttpStatusCode.OK, twice);
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM sync_outbox WHERE doc_id = @session", new { session }));

        await using var c = await db.Factory.OpenAsync();
        var payload = await DocumentSnapshot.ReadAsync(c, null, SyncDocTypes.StockCount, session, default);
        Assert.Equal(["stock_counts", "stock_count_lines"], payload["tables"]!.AsArray().Select(t => t!["table"]!.GetValue<string>()));
        Assert.DoesNotContain("expiry_key", payload["tables"]![1]!["rows"]![0]!.AsObject().Select(p => p.Key));   // generated: never sent
        // DEFAULT CURRENT_TIMESTAMP columns are real data: created_at travels exactly as stored.
        var stored = await c.ExecuteScalarAsync<DateTime>("SELECT created_at FROM stock_counts WHERE id = @session", new { session });
        Assert.Equal(stored.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture), payload["tables"]![0]!["rows"]![0]!["created_at"]!.GetValue<string>());
    }

    [DatabaseFact]
    public async Task A_second_expiry_of_a_counted_product_must_be_decided_before_submitting()
    {
        var location = await LocationAsync();
        var product = await db.CreateSellableProductAsync(1000m, trackExpiry: true);
        var e1 = new DateOnly(2027, 1, 31);
        var e2 = new DateOnly(2027, 2, 28);
        await StockAsync(location, product.ProductId, 3m, e1);
        await StockAsync(location, product.ProductId, 2m, e2);
        var (_, token) = await CounterAsync();
        var session = await SessionAsync(token, location);
        await CountAsync(token, session, product.ProductUnitId, 3m, e1);

        var (refused, why) = await _client.PostAsync($"/api/v1/stock-counts/{session}/submit", new { }, token);
        Assert.Equal((HttpStatusCode.Conflict, "uncounted"), (refused, why.Str("code")));
        var (_, uncounted) = await _client.GetAsync($"/api/v1/stock-counts/{session}/uncounted", token);
        Assert.Equal("2027-02-28", Assert.Single(uncounted.EnumerateArray()).Str("expiry_date"));

        // Decided by counting it (0 found would be "anggap 0"): now it can be submitted.
        await CountAsync(token, session, product.ProductUnitId, 1m, e2);
        var (ok, _) = await _client.PostAsync($"/api/v1/stock-counts/{session}/submit", new { }, token);
        Assert.Equal(HttpStatusCode.OK, ok);
    }

    [DatabaseFact]
    public async Task A_partial_count_by_category_refuses_other_products_and_needs_no_uncounted_check()
    {
        var location = await LocationAsync();
        var category = Guid.CreateVersion7();
        await using (var c = await db.Factory.OpenAsync())
            await c.ExecuteAsync("INSERT INTO categories (id, name) VALUES (@category, @name)", new { category, name = "Kat " + category.ToString("N")[..8] });
        var inside = await db.CreateSellableProductAsync(1000m);
        var outside = await db.CreateSellableProductAsync(1000m);
        await using (var c = await db.Factory.OpenAsync())
            await c.ExecuteAsync("UPDATE products SET category_id = @category WHERE id = @ProductId", new { category, inside.ProductId });
        await StockAsync(location, inside.ProductId, 2m);
        await StockAsync(location, outside.ProductId, 9m);
        var (_, token) = await CounterAsync();
        var session = await SessionAsync(token, location, "PARTIAL", [category]);

        var (status, body) = await CountAsync(token, session, outside.ProductUnitId, 1m);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "out_of_scope"), (status, body.Str("code")));
        await CountAsync(token, session, inside.ProductUnitId, 2m);

        var (_, sheet) = await _client.GetAsync($"/api/v1/stock-counts/{session}/sheet", token);
        var row = Assert.Single(sheet.EnumerateArray());
        Assert.False(row.TryGetProperty("system_qty", out _));
        var (ok, _) = await _client.PostAsync($"/api/v1/stock-counts/{session}/submit", new { }, token);
        Assert.Equal(HttpStatusCode.OK, ok);
    }

    [DatabaseFact]
    public async Task Without_blind_count_the_counter_sees_the_system_stock_and_sessions_are_listed()
    {
        var location = await LocationAsync();
        var product = await db.CreateSellableProductAsync(1000m);
        await StockAsync(location, product.ProductId, 7m);
        var (_, token) = await CounterAsync();
        var session = await SessionAsync(token, location);
        await using var c = await db.Factory.OpenAsync();
        var setting = Guid.CreateVersion7();
        await c.ExecuteAsync("INSERT INTO settings (id, branch_id, setting_key, setting_value) VALUES (@setting, @BranchId, @key, 'false')",
            new { setting, db.BranchId, key = StockCountService.BlindSetting });
        try
        {
            var (_, line) = await CountAsync(token, session, product.ProductUnitId, 6m);
            Assert.Equal(7m, line.Dec("system_qty"));
            var (_, options) = await _client.GetAsync("/api/v1/stock-counts/options", token);
            Assert.False(options.GetProperty("blind").GetBoolean());
        }
        finally
        {
            await c.ExecuteAsync("DELETE FROM settings WHERE id = @setting", new { setting });
        }
        var (_, list) = await _client.GetAsync("/api/v1/stock-counts?status=COUNTING", token);
        Assert.Contains(list.EnumerateArray(), s => s.GetProperty("id").GetGuid() == session && s.GetProperty("line_count").GetInt32() == 1);
    }

    [DatabaseFact]
    public async Task Stok_awal_is_full_never_blind_only_for_a_new_location_and_adjusts_with_the_opening_reason_after_approval()
    {
        var location = await LocationAsync();
        var product = await db.CreateSellableProductAsync(1000m);
        var (userId, token) = await CounterAsync();
        Task<(HttpStatusCode Status, JsonElement Body)> OpeningAsync(Guid id, Guid at, string scope = "FULL") =>
            _client.PostAsync("/api/v1/stock-counts", new { Id = id, LocationId = at, Scope = scope, Kind = StockCountRules.Opening }, token);

        var (partial, refused) = await OpeningAsync(Guid.CreateVersion7(), location, "PARTIAL");
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "opening_scope"), (partial, refused.Str("code")));
        var used = await LocationAsync();
        await StockAsync(used, product.ProductId, 1m);
        var (history, refusedUsed) = await OpeningAsync(Guid.CreateVersion7(), used);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "location_has_stock_history"), (history, refusedUsed.Str("code")));

        var session = Guid.CreateVersion7();
        var (ok, created) = await OpeningAsync(session, location);
        Assert.Equal(HttpStatusCode.OK, ok);
        Assert.Equal((StockCountRules.Opening, false), (created.Str("kind"), created.GetProperty("blind").GetBoolean()));   // blind setting ignored
        var (second, refusedSecond) = await OpeningAsync(Guid.CreateVersion7(), location);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "opening_pending"), (second, refusedSecond.Str("code")));

        var (_, sheet) = await _client.GetAsync($"/api/v1/stock-counts/{session}/sheet", token);   // no balances yet: every product
        var sku = await ScalarAsync<string>("SELECT sku FROM products WHERE id = @ProductId", new { product.ProductId });
        Assert.Contains(sheet.EnumerateArray(), r => r.Str("sku") == sku);

        var (_, line) = await CountAsync(token, session, product.ProductUnitId, 12m);
        Assert.Equal((12m, 0m), (line.Dec("counted_qty"), line.Dec("system_qty")));
        var (submitted, _) = await _client.PostAsync($"/api/v1/stock-counts/{session}/submit", new { }, token);
        Assert.Equal(HttpStatusCode.OK, submitted);

        // HQ approves (the pulled row), the node adjusts with "Saldo awal".
        await using (var c = await db.Factory.OpenAsync())
        {
            await c.ExecuteAsync(
                """
                INSERT INTO stock_count_approvals (id, stock_count_id, decision, decided_by, decided_at, version)
                VALUES (@id, @session, 'APPROVED', @userId, UTC_TIMESTAMP(3), 0)
                """, new { id = Guid.CreateVersion7(), session, userId });
        }
        using (var scope = _factory.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<StockCountAdjuster>().ApplyApprovedAsync() >= 1);
        Assert.Equal(ReasonCodes.Opening, await ScalarAsync<string>(
            "SELECT r.code FROM stock_adjustments a JOIN reasons r ON r.id = a.reason_id WHERE a.stock_count_id = @session", new { session }));
        Assert.Equal(12m, await ScalarAsync<decimal>(
            "SELECT base_qty FROM stock_balances WHERE location_id = @location AND product_id = @ProductId", new { location, product.ProductId }));
        var (_, list) = await _client.GetAsync("/api/v1/stock-counts", token);
        Assert.Contains(list.EnumerateArray(), s => s.GetProperty("id").GetGuid() == session && s.Str("kind") == StockCountRules.Opening);

        var (again, refusedAgain) = await OpeningAsync(Guid.CreateVersion7(), location);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "location_has_stock_history"), (again, refusedAgain.Str("code")));
    }

    [DatabaseFact]
    public async Task Stock_count_needs_its_permission()
    {
        var (_, viewer) = await CounterAsync(Permissions.StockView);
        var (status, _) = await _client.GetAsync("/api/v1/stock-counts", viewer);
        Assert.Equal(HttpStatusCode.Forbidden, status);
    }
}
