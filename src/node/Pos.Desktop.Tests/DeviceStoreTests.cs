using System.Runtime.Versioning;
using Pos.Desktop.Services;
using Pos.Shared.Devices;

namespace Pos.Desktop.Tests;

/// <summary>The device credential file: DPAPI LocalMachine, never plain text, unreadable file = activate again.</summary>
[SupportedOSPlatform("windows")]
public sealed class DeviceStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pos-device-" + Guid.NewGuid().ToString("N"));

    private string PathName => Path.Combine(_dir, "device.dat");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Default_path_is_in_program_data()
    {
        Assert.EndsWith(Path.Combine("PosDesktop", "device.dat"), DpapiDeviceStore.DefaultPath);
    }

    [Fact]
    public void Credential_and_pending_request_round_trip_encrypted()
    {
        var pending = new PendingActivation(Guid.CreateVersion7(), DeviceActivationRules.NewSecret(), "Kasir 1", "CASHIER_PC");
        new DpapiDeviceStore(PathName).Save(new DeviceIdentityData(Samples.Credential, pending));

        var loaded = new DpapiDeviceStore(PathName).Load();

        Assert.Equal(new DeviceIdentityData(Samples.Credential, pending), loaded);
        var raw = File.ReadAllBytes(PathName);
        Assert.DoesNotContain(Samples.Credential.Split('.')[1], System.Text.Encoding.UTF8.GetString(raw));
        Assert.DoesNotContain(pending.Claim, System.Text.Encoding.UTF8.GetString(raw));
    }

    [Fact]
    public void Missing_or_unreadable_file_means_not_activated()
    {
        Assert.Equal(DeviceIdentityData.Empty, new DpapiDeviceStore(PathName).Load());

        Directory.CreateDirectory(_dir);
        File.WriteAllText(PathName, "copied from another PC");
        var device = new DeviceState(new DpapiDeviceStore(PathName));

        Assert.False(device.IsActivated);
        Assert.Null(device.DeviceId);
    }

    [Fact]
    public void Device_state_reads_the_device_id_from_the_credential()
    {
        var device = Samples.Device();

        Assert.True(device.IsActivated);
        Assert.Equal(Samples.DeviceId, device.DeviceId);
        Assert.Throws<ArgumentException>(() => device.Activate("not-a-credential"));
    }
}
