using Pos.Shared.Devices;

namespace Pos.Tests.Devices;

public class DeviceActivationRulesTests
{
    private static readonly string Claim = DeviceActivationRules.Hash("claim");

    [Fact]
    public void A_valid_request_passes()
    {
        DeviceActivationRules.CheckRequest("Kasir 1", DeviceTypes.CashierPc, "fp", Claim);
        DeviceActivationRules.CheckRequest(new string('x', 100), DeviceTypes.AdminPc, new string('f', 128), Claim);
    }

    [Theory]
    [InlineData("", "CASHIER_PC", "fp", "invalid_name")]
    [InlineData("   ", "CASHIER_PC", "fp", "invalid_name")]
    [InlineData(null, "CASHIER_PC", "fp", "invalid_name")]
    [InlineData("Kasir", "ANDROID", "fp", "invalid_type")]                 // not activatable from Windows
    [InlineData("Kasir", "NODE_SERVER", "fp", "invalid_type")]
    [InlineData("Kasir", null, "fp", "invalid_type")]
    [InlineData("Kasir", "CASHIER_PC", "", "invalid_fingerprint")]
    public void Bad_requests_are_refused_with_a_code(string? name, string? type, string? fingerprint, string code)
    {
        var ex = Assert.Throws<DeviceActivationException>(() => DeviceActivationRules.CheckRequest(name, type, fingerprint, Claim));
        Assert.Equal(code, ex.Code);
        Assert.Equal("invalid_name", Assert.Throws<DeviceActivationException>(
            () => DeviceActivationRules.CheckRequest(new string('x', 101), DeviceTypes.CashierPc, "fp", Claim)).Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("abc")]
    [InlineData("ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789")]   // upper case is not our hash
    public void The_claim_must_be_a_sha256_hex(string? claim) =>
        Assert.Equal("invalid_claim", Assert.Throws<DeviceActivationException>(
            () => DeviceActivationRules.CheckRequest("Kasir", DeviceTypes.CashierPc, "fp", claim)).Code);

    [Fact]
    public void Secrets_are_random_256_bit_and_only_their_hash_is_compared()
    {
        var a = DeviceActivationRules.NewSecret();
        var b = DeviceActivationRules.NewSecret();
        Assert.NotEqual(a, b);
        Assert.Equal(43, a.Length);                                           // 32 bytes base64url, no padding
        Assert.DoesNotContain('=', a);
        var hash = DeviceActivationRules.Hash(a);
        Assert.True(DeviceActivationRules.IsHash(hash));
        Assert.True(DeviceActivationRules.Matches(a, hash));
        Assert.False(DeviceActivationRules.Matches(b, hash));
        Assert.False(DeviceActivationRules.Matches(a, null));
    }

    [Fact]
    public void A_credential_is_the_device_id_and_the_secret()
    {
        var id = Guid.CreateVersion7();
        var secret = DeviceActivationRules.NewSecret();
        var credential = DeviceActivationRules.Credential(id, secret);
        Assert.True(DeviceActivationRules.TryParse(credential, out var parsedId, out var parsedSecret));
        Assert.Equal((id, secret), (parsedId, parsedSecret));

        Assert.False(DeviceActivationRules.TryParse(id.ToString(), out _, out _));            // the old plain X-Device-Id
        Assert.False(DeviceActivationRules.TryParse($"{id}.short", out _, out _));
        Assert.False(DeviceActivationRules.TryParse($"not-a-guid.{secret}", out _, out _));
        Assert.False(DeviceActivationRules.TryParse(null, out _, out _));
        Assert.False(DeviceActivationRules.TryParse($"{id}.", out _, out _));
    }

    [Fact]
    public void Status_without_a_decision_is_pending_and_every_status_has_indonesian_text()
    {
        Assert.Equal(DeviceStatus.Pending, DeviceStatus.Of(null));
        Assert.Equal(DeviceStatus.Revoked, DeviceStatus.Of(DeviceStatus.Revoked));
        Assert.Equal("Dicabut pusat", DeviceStatus.Text(DeviceStatus.Revoked));
        Assert.Equal("Menunggu persetujuan pusat", DeviceStatus.Text(DeviceStatus.Pending));
        Assert.Equal("PC Kasir", DeviceTypes.Text(DeviceTypes.CashierPc));
    }

    [Fact]
    public void The_fingerprint_hides_the_machine_id_and_ignores_case_and_spaces()
    {
        var fp = DeviceActivationRules.Fingerprint(" 4C4C4544-0042 ");
        Assert.Equal(fp, DeviceActivationRules.Fingerprint("4c4c4544-0042"));
        Assert.DoesNotContain("4c4c", fp);
        Assert.True(DeviceActivationRules.IsHash(fp));
    }

    [Fact]
    public void A_request_must_carry_the_fingerprint_recorded_for_the_device()
    {
        var recorded = DeviceActivationRules.Fingerprint("MG-1");

        Assert.True(DeviceActivationRules.SameFingerprint(recorded, recorded));
        Assert.False(DeviceActivationRules.SameFingerprint(DeviceActivationRules.Fingerprint("MG-2"), recorded));   // another PC
        Assert.False(DeviceActivationRules.SameFingerprint(null, recorded));
        Assert.False(DeviceActivationRules.SameFingerprint("", recorded));
        Assert.False(DeviceActivationRules.SameFingerprint(recorded.ToUpperInvariant(), recorded));
        Assert.False(DeviceActivationRules.SameFingerprint(recorded, null));
    }

    [Fact]
    public void This_machine_has_a_stable_fingerprint()
    {
        var first = DeviceActivationRules.CurrentMachineFingerprint();

        Assert.True(DeviceActivationRules.IsHash(first));
        Assert.Equal(first, DeviceActivationRules.CurrentMachineFingerprint());
    }
}
