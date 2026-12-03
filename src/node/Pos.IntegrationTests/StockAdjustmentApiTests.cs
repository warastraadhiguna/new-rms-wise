using System.Net;
using System.Text.Json;
using Dapper;
using Pos.IntegrationTests.Infrastructure;
using Pos.NodeService.Stock;
using Pos.Shared.Auth;
using Pos.Shared.Stock;

namespace Pos.IntegrationTests;

/// <summary>
/// Penyesuaian Stok manual (Tugas 16c): signed quantities into exact buckets, keterangan and expiry required, the
/// stock-count reason not offered, supervisor approval above stock.adjust_approval_qty (default 10), number PS, outbox,
/// idempotent client id, list, Kartu Stok.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class StockAdjustmentApiTests(DatabaseFixture db) : IAsyncLifetime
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

    private sealed record User(Guid Id, string Name, string Token);

    private async Task<User> UserAsync(params string[] permissions)
    {
        var name = "ps" + Guid.NewGuid().ToString("N")[..12];
        var id = await db.CreateUserAsync(name, "secret-1", roles: [(JsonSerializer.Serialize(permissions), (Guid?)db.NodeId)]);
        return new User(id, name, db.TokenFor(id, name, permissions));
    }

    private async Task<T> ScalarAsync<T>(string sql, object? args = null)
    {
        await using var c = await db.Factory.OpenAsync();
        return await c.ExecuteScalarAsync<T>(sql, args) ?? throw new InvalidOperationException("No value.");
    }

    private async Task<Guid> ReasonAsync(string name = "Barang rusak")
    {
        await using var c = await db.Factory.OpenAsync();
        var id = await c.ExecuteScalarAsync<Guid?>("SELECT id FROM reasons WHERE type = 'ADJUSTMENT' AND name = @name", new { name });
        if (id is { } existing)
            return existing;
        var created = Guid.CreateVersion7();
        await c.ExecuteAsync("INSERT INTO reasons (id, type, name) VALUES (@created, 'ADJUSTMENT', @name)", new { created, name });
        return created;
    }

    private async Task<decimal> BucketAsync(Guid product, DateOnly? expiry) =>
        await ScalarAsync<decimal>(
            "SELECT COALESCE(SUM(base_qty), 0) FROM stock_balances WHERE location_id = @LocationA AND product_id = @product AND expiry_key = @key",
            new { db.LocationA, product, key = StockExpiryKey.ToKey(expiry).ToDateTime(TimeOnly.MinValue) });

    private Task<(HttpStatusCode Status, JsonElement Body)> SaveAsync(User user, Guid id, Guid reason, string? notes,
        IEnumerable<object> lines, string? token = null) =>
        _client.PostAsync("/api/v1/stock-adjustments",
            new { Id = id, LocationId = db.LocationA, ReasonId = reason, Notes = notes, Lines = lines, ApprovalToken = token }, user.Token);

    [DatabaseFact]
    public async Task Signed_quantities_go_into_exact_buckets_with_number_ps_outbox_and_the_stock_card()
    {
        var e1 = new DateOnly(2027, 1, 31);
        var e2 = new DateOnly(2027, 6, 30);
        var milk = await db.CreateSellableProductAsync(1000m, trackExpiry: true, stock: [(e1, 5m), (e2, 5m)]);
        var sugar = await db.CreateSellableProductAsync(1000m);
        var user = await UserAsync(Permissions.StockAdjust, Permissions.StockView);
        var id = Guid.CreateVersion7();

        // -3 from the LATER expiry (not FEFO: the damaged ones are those), +2 sugar.
        var (status, body) = await SaveAsync(user, id, await ReasonAsync(), "Kemasan bocor",
        [
            new { milk.ProductUnitId, Qty = -3m, ExpiryDate = (DateOnly?)e2 },
            new { sugar.ProductUnitId, Qty = 2m, ExpiryDate = (DateOnly?)null },
        ]);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.StartsWith("TK01-PS-", body.Str("number"));
        Assert.Equal(("Barang rusak", "Kemasan bocor"), (body.Str("reason_name"), body.Str("notes")));
        Assert.Equal(2, body.GetProperty("lines").GetArrayLength());
        Assert.Equal((5m, 2m), (await BucketAsync(milk.ProductId, e1), await BucketAsync(milk.ProductId, e2)));
        Assert.Equal(2m, await BucketAsync(sugar.ProductId, null));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM sync_outbox WHERE doc_type = 'STOCK_ADJUSTMENT' AND doc_id = @id", new { id }));

        var (_, card) = await _client.GetAsync($"/api/v1/stock/card?product_id={milk.ProductId}&location_id={db.LocationA}", user.Token);
        Assert.Contains(card.GetProperty("rows").EnumerateArray(),
            r => r.Str("doc_label") == "Penyesuaian" && r.Str("doc_number") == body.Str("number") && r.Dec("qty_out") == 3m);

        // The same id again: stored once.
        var (again, replay) = await SaveAsync(user, id, await ReasonAsync(), "Kemasan bocor", [new { sugar.ProductUnitId, Qty = 2m, ExpiryDate = (DateOnly?)null }]);
        Assert.Equal((HttpStatusCode.OK, body.Str("number")), (again, replay.Str("number")));
        Assert.Equal(2m, await BucketAsync(sugar.ProductId, null));

        var (_, list) = await _client.GetAsync("/api/v1/stock-adjustments", user.Token);
        Assert.Contains(list.EnumerateArray(), a => a.GetProperty("id").GetGuid() == id && a.GetProperty("line_count").GetInt32() == 2);
    }

    [DatabaseFact]
    public async Task Keterangan_expiry_and_a_proper_reason_are_required()
    {
        var milk = await db.CreateSellableProductAsync(1000m, trackExpiry: true);
        var user = await UserAsync(Permissions.StockAdjust);
        var reason = await ReasonAsync();

        var (s1, b1) = await SaveAsync(user, Guid.CreateVersion7(), reason, " ", [new { milk.ProductUnitId, Qty = -1m, ExpiryDate = (DateOnly?)new DateOnly(2027, 1, 1) }]);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "notes_required"), (s1, b1.Str("code")));
        var (s2, b2) = await SaveAsync(user, Guid.CreateVersion7(), reason, "hilang", [new { milk.ProductUnitId, Qty = -1m, ExpiryDate = (DateOnly?)null }]);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "expiry_required"), (s2, b2.Str("code")));
        var (s3, b3) = await SaveAsync(user, Guid.CreateVersion7(), await ScalarAsync<Guid>("SELECT id FROM reasons WHERE code = @code", new { code = ReasonCodes.StockCount }), "hilang",
            [new { milk.ProductUnitId, Qty = -1m, ExpiryDate = (DateOnly?)new DateOnly(2027, 1, 1) }]);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "unknown_reason"), (s3, b3.Str("code")));

        var (_, options) = await _client.GetAsync("/api/v1/stock-adjustments/options", user.Token);
        Assert.DoesNotContain(options.GetProperty("reasons").EnumerateArray(), r => r.Str("name") is "Selisih stok opname" or "Saldo awal");
        Assert.Equal(10m, options.Dec("approval_limit"));
    }

    [DatabaseFact]
    public async Task Above_the_limit_a_supervisor_approves_or_the_user_holds_stock_adjust_approve()
    {
        var sugar = await db.CreateSellableProductAsync(1000m, stock: [(null, 50m)]);
        var staff = await UserAsync(Permissions.StockAdjust);
        var supervisor = await UserAsync(Permissions.StockAdjust, Permissions.StockAdjustApprove);
        var reason = await ReasonAsync("Hilang");
        object[] big = [new { sugar.ProductUnitId, Qty = -11m, ExpiryDate = (DateOnly?)null }];

        var (refused, why) = await SaveAsync(staff, Guid.CreateVersion7(), reason, "hilang dicuri", big);
        Assert.Equal((HttpStatusCode.Forbidden, "adjust_approval_required"), (refused, why.Str("code")));
        var (small, _) = await SaveAsync(staff, Guid.CreateVersion7(), reason, "hilang", [new { sugar.ProductUnitId, Qty = -10m, ExpiryDate = (DateOnly?)null }]);
        Assert.Equal(HttpStatusCode.OK, small);

        var (_, approval) = await _client.PostAsync("/api/v1/auth/approve",
            new { Action = Permissions.StockAdjustApprove, Username = supervisor.Name, Password = "secret-1" }, staff.Token);
        var (ok, saved) = await SaveAsync(staff, Guid.CreateVersion7(), reason, "hilang dicuri", big, approval.Str("approval_token"));
        Assert.Equal(HttpStatusCode.OK, ok);
        Assert.Equal(supervisor.Id, await ScalarAsync<Guid>("SELECT approved_by FROM stock_adjustments WHERE number = @n", new { n = saved.Str("number") }));

        var (own, _) = await SaveAsync(supervisor, Guid.CreateVersion7(), reason, "hilang dicuri", big);
        Assert.Equal(HttpStatusCode.OK, own);
        Assert.Equal(50m - 10m - 11m - 11m, await BucketAsync(sugar.ProductId, null));

        var (_, viewer) = (0, (await UserAsync(Permissions.StockView)).Token);
        var (forbidden, _) = await _client.GetAsync("/api/v1/stock-adjustments", viewer);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden);
    }
}
