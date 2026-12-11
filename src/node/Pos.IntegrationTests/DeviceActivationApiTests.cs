using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Pos.IntegrationTests.Infrastructure;
using Pos.NodeService.Sync;
using Pos.Shared.Auth;
using Pos.Shared.Devices;
using Pos.Shared.Sync;

namespace Pos.IntegrationTests;

/// <summary>
/// Device activation at the node (Tugas 18b): an anonymous PC asks, the request goes to HQ in the outbox, HQ's
/// decision arrives as a pulled devices row, the PC gets its credential once, uses it, and is refused after HQ revokes.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class DeviceActivationApiTests(DatabaseFixture db) : IAsyncLifetime
{
    private NodeServiceFactory _factory = null!;
    private HttpClient _bare = null!;

    public Task InitializeAsync()
    {
        if (TestDatabase.IsConfigured)
        {
            _factory = new NodeServiceFactory(db);
            _bare = _factory.CreateClient();
            _bare.DefaultRequestHeaders.Remove(ApiClient.DeviceHeader);          // a PC that is not activated yet
        }
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _bare?.Dispose();
        if (_factory is not null)
            await _factory.DisposeAsync();
    }

    private async Task<(Guid Id, string Claim, JsonElement Body)> RequestAsync(string name = "Kasir Depan")
    {
        var id = Guid.CreateVersion7();
        var claim = DeviceActivationRules.NewSecret();
        var (status, body) = await _bare.PostAsync("/api/v1/device-activations", new
        {
            Id = id, Name = name, Type = DeviceTypes.CashierPc, Fingerprint = MachineOf(id),
            ClaimHash = DeviceActivationRules.Hash(claim), MachineName = "KASIR-01", AppVersion = "1.0.0",
        });
        Assert.Equal(HttpStatusCode.OK, status);
        return (id, claim, body);
    }

    /// <summary>The fingerprint of the PC that made request <paramref name="activationId"/>.</summary>
    private static string MachineOf(Guid activationId) => DeviceActivationRules.Fingerprint("MG-" + activationId);

    private Task<(HttpStatusCode Status, JsonElement Body)> CheckAsync(Guid id, string claim) =>
        _bare.PostAsync($"/api/v1/device-activations/{id}/check", new { Claim = claim });

    /// <summary>HQ's devices row arriving through a pull page, applied by the real MasterDataApplier.</summary>
    private async Task PullDeviceAsync(Guid deviceId, Guid activationId, string status, string? notes = null)
    {
        await using var c = await db.Factory.OpenAsync();
        var cursor = long.Parse(await c.ExecuteScalarAsync<string?>("SELECT state_value FROM sync_state WHERE state_key = @k",
            new { k = SyncState.MasterVersion }) ?? "0", CultureInfo.InvariantCulture);
        var row = new JsonObject
        {
            ["id"] = deviceId.ToString(), ["node_id"] = db.NodeId.ToString(), ["activation_id"] = activationId.ToString(),
            ["name"] = "Kasir Depan", ["type"] = DeviceTypes.CashierPc, ["fingerprint"] = MachineOf(activationId), ["public_key"] = "",
            ["status"] = status, ["approved_by"] = db.Seed.AdminId.ToString(), ["approved_at"] = "2026-12-11 08:00:00.000",
            ["notes"] = notes, ["version"] = cursor, ["deleted_at"] = null,
        };
        await _factory.Services.GetRequiredService<MasterDataApplier>().ApplyAsync(
            new PullPage(cursor, cursor, cursor, false, [new PullChange("devices", cursor, row)]), CancellationToken.None);
    }

    [DatabaseFact]
    public async Task A_pc_asks_hq_approves_it_gets_its_credential_once_uses_it_and_is_refused_after_revocation()
    {
        var (id, claim, requested) = await RequestAsync();
        Assert.Equal((DeviceStatus.Pending, "Menunggu persetujuan pusat"), (requested.Str("status"), requested.Str("status_text")));
        Assert.Equal(JsonValueKind.Null, requested.GetProperty("credential").ValueKind);

        // Queued for HQ: only the request row, never the claim.
        await using (var c = await db.Factory.OpenAsync())
        {
            var payload = await c.ExecuteScalarAsync<string>("SELECT CAST(payload AS CHAR) FROM sync_outbox WHERE doc_type = @t AND doc_id = @id",
                new { t = SyncDocTypes.DeviceActivation, id });
            using var doc = JsonDocument.Parse(payload!);
            var table = Assert.Single(doc.RootElement.GetProperty("tables").EnumerateArray());
            Assert.Equal("device_activations", table.Str("table"));
            Assert.Equal(("Kasir Depan", "KASIR-01"), (table.GetProperty("rows")[0].Str("name"), table.GetProperty("rows")[0].Str("machine_name")));
            Assert.DoesNotContain("claim", payload, StringComparison.OrdinalIgnoreCase);
        }

        var (wrongClaim, _) = await CheckAsync(id, DeviceActivationRules.NewSecret());
        Assert.Equal(HttpStatusCode.NotFound, wrongClaim);
        var (_, waiting) = await CheckAsync(id, claim);
        Assert.Equal((DeviceStatus.Pending, false), (waiting.Str("status"), waiting.GetProperty("credential_issued").GetBoolean()));

        var deviceId = Guid.CreateVersion7();
        await PullDeviceAsync(deviceId, id, DeviceStatus.Active);
        var (_, approved) = await CheckAsync(id, claim);
        Assert.Equal((DeviceStatus.Active, deviceId), (approved.Str("status"), approved.GetProperty("device_id").GetGuid()));
        var credential = approved.Str("credential");
        Assert.StartsWith(deviceId + ".", credential);
        var (_, again) = await CheckAsync(id, claim);
        Assert.Equal((JsonValueKind.Null, true), (again.GetProperty("credential").ValueKind, again.GetProperty("credential_issued").GetBoolean()));
        await using (var c = await db.Factory.OpenAsync())
        {
            var stored = await c.ExecuteScalarAsync<string>("SELECT secret_hash FROM device_credentials WHERE activation_id = @id", new { id });
            Assert.DoesNotContain(credential.Split('.')[1], stored!);                // only the hash is kept
        }

        // The PC works with its credential, and the store admin sees the request.
        var admin = db.TokenFor(db.Seed.AdminId, "admin", [Permissions.DeviceView]);
        using var pc = _factory.CreateClient();
        pc.DefaultRequestHeaders.Remove(ApiClient.DeviceHeader);
        pc.DefaultRequestHeaders.Add(ApiClient.DeviceHeader, credential);
        pc.DefaultRequestHeaders.Remove(ApiClient.FingerprintHeader);
        pc.DefaultRequestHeaders.Add(ApiClient.FingerprintHeader, MachineOf(id));
        var (listed, list) = await pc.GetAsync("/api/v1/device-activations", admin);
        Assert.Equal(HttpStatusCode.OK, listed);
        var item = list.EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == id);
        Assert.Equal(("Aktif", "PC Kasir", true), (item.Str("status_text"), item.Str("type_text"), item.GetProperty("credential_issued").GetBoolean()));
        var (forbidden, _) = await pc.GetAsync("/api/v1/device-activations", db.CashierToken());
        Assert.Equal(HttpStatusCode.Forbidden, forbidden);

        // The same valid credential copied to another computer (or sent without the fingerprint) is refused.
        foreach (var otherMachine in new[] { DeviceActivationRules.Fingerprint("MG-other-pc"), null })
        {
            using var copy = _factory.CreateClient();
            copy.DefaultRequestHeaders.Remove(ApiClient.DeviceHeader);
            copy.DefaultRequestHeaders.Remove(ApiClient.FingerprintHeader);
            copy.DefaultRequestHeaders.Add(ApiClient.DeviceHeader, credential);
            if (otherMachine is not null)
                copy.DefaultRequestHeaders.Add(ApiClient.FingerprintHeader, otherMachine);
            var (mismatch, refused) = await copy.GetAsync("/api/v1/device-activations", admin);
            Assert.Equal((HttpStatusCode.Forbidden, "device_mismatch"), (mismatch, refused.Str("code")));
            Assert.Contains("tidak cocok dengan komputer ini", refused.GetProperty("detail").GetString());
        }

        // HQ revokes: refused at once after the pull, with a clear message.
        await PullDeviceAsync(deviceId, id, DeviceStatus.Revoked);
        var (revoked, refusal) = await pc.GetAsync("/api/v1/sync/status", admin);
        Assert.Equal((HttpStatusCode.Forbidden, "device_revoked"), (revoked, refusal.Str("code")));
        Assert.Contains("dicabut oleh pusat", refusal.GetProperty("detail").GetString() ?? refusal.Str("message"));
    }

    [DatabaseFact]
    public async Task A_rejected_request_gets_no_credential_and_bad_requests_are_refused()
    {
        var (id, claim, _) = await RequestAsync("Laptop Bos");
        await PullDeviceAsync(Guid.CreateVersion7(), id, DeviceStatus.Rejected, "Bukan perangkat toko");
        var (_, rejected) = await CheckAsync(id, claim);
        Assert.Equal((DeviceStatus.Rejected, "Bukan perangkat toko"), (rejected.Str("status"), rejected.Str("notes")));
        Assert.Equal(JsonValueKind.Null, rejected.GetProperty("credential").ValueKind);

        // The same request sent again is fine; the same id with another claim is not.
        var (resent, _) = await _bare.PostAsync("/api/v1/device-activations", new
        {
            Id = id, Name = "Laptop Bos", Type = DeviceTypes.CashierPc, Fingerprint = "fp", ClaimHash = DeviceActivationRules.Hash(claim),
        });
        Assert.Equal(HttpStatusCode.OK, resent);
        var (conflict, body) = await _bare.PostAsync("/api/v1/device-activations", new
        {
            Id = id, Name = "Laptop Bos", Type = DeviceTypes.CashierPc, Fingerprint = "fp", ClaimHash = DeviceActivationRules.Hash("other"),
        });
        Assert.Equal((HttpStatusCode.Conflict, "activation_exists"), (conflict, body.Str("code")));

        var (badType, typeBody) = await _bare.PostAsync("/api/v1/device-activations", new
        {
            Id = Guid.CreateVersion7(), Name = "X", Type = "NODE_SERVER", Fingerprint = "fp", ClaimHash = DeviceActivationRules.Hash("c"),
        });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "invalid_type"), (badType, typeBody.Str("code")));
    }
}
