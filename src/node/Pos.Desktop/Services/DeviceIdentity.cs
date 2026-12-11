using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using Pos.Shared.Devices;
using Pos.Shared.Sync;

namespace Pos.Desktop.Services;

/// <summary>An activation request this PC sent and is waiting for; <paramref name="Claim"/> proves the PC made it.</summary>
public sealed record PendingActivation(Guid Id, string Claim, string Name, string Type);

/// <param name="Credential">"&lt;device id&gt;.&lt;secret&gt;" from the Node Service after HQ approved this PC.</param>
public sealed record DeviceIdentityData(string? Credential, PendingActivation? Pending)
{
    public static readonly DeviceIdentityData Empty = new(null, null);
}

public interface IDeviceStore
{
    DeviceIdentityData Load();

    void Save(DeviceIdentityData data);
}

/// <summary>
/// The device credential and a pending activation in <c>%ProgramData%\PosDesktop\device.dat</c>, encrypted with DPAPI
/// LocalMachine: every Windows user of this PC can use it, a copy on another PC cannot be read (= needs activation).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiDeviceStore(string path) : IDeviceStore
{
    private static readonly byte[] Entropy = "Pos.Desktop.Device.v1"u8.ToArray();

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PosDesktop", "device.dat");

    public DeviceIdentityData Load()
    {
        if (!File.Exists(path))
            return DeviceIdentityData.Empty;
        try
        {
            var json = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.LocalMachine);
            return JsonSerializer.Deserialize<DeviceIdentityData>(json, PosJson.Options) ?? DeviceIdentityData.Empty;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException)
        {
            return DeviceIdentityData.Empty;           // unreadable (e.g. copied from another PC): activate again
        }
    }

    public void Save(DeviceIdentityData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(data, PosJson.Options), Entropy, DataProtectionScope.LocalMachine);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>
/// This PC's device identity for the whole app: the credential every Node Service request carries, the pending
/// activation, and the reason the node refused the device (revoked, unknown) so the activation screen can show it.
/// </summary>
public sealed class DeviceState
{
    private readonly IDeviceStore _store;
    private DeviceIdentityData _data;

    public DeviceState(IDeviceStore store)
    {
        _store = store;
        _data = store.Load();
        if (_data.Credential is { } credential && !DeviceActivationRules.TryParse(credential, out _, out _))
            _data = _data with { Credential = null };
    }

    public string? Credential => _data.Credential;

    public bool IsActivated => _data.Credential is not null;

    /// <summary>The device id inside the credential (local cart files are per device).</summary>
    public Guid? DeviceId => DeviceActivationRules.TryParse(_data.Credential, out var id, out _) ? id : null;

    public PendingActivation? Pending => _data.Pending;

    /// <summary>Why the node refused this PC last time (shown on the activation screen), null when it did not.</summary>
    public string? RejectionMessage { get; private set; }

    /// <summary>The node refused the stored credential (revoked by HQ, unknown): the app returns to activation.</summary>
    public event EventHandler? Rejected;

    public void Activate(string credential)
    {
        if (!DeviceActivationRules.TryParse(credential, out _, out _))
            throw new ArgumentException("Kredensial perangkat tidak valid.", nameof(credential));
        Save(new DeviceIdentityData(credential, null));
        RejectionMessage = null;
    }

    public void SetPending(PendingActivation? pending) => Save(_data with { Pending = pending });

    /// <summary>Forgets the credential (it no longer works) and tells the app.</summary>
    public void Reject(string message)
    {
        if (_data.Credential is not null)
            Save(_data with { Credential = null });
        RejectionMessage = message;
        Rejected?.Invoke(this, EventArgs.Empty);
    }

    private void Save(DeviceIdentityData data)
    {
        _store.Save(data);
        _data = data;
    }
}

/// <summary>The machine fingerprint sent with an activation request (SHA-256 of Windows' MachineGuid).</summary>
public static class MachineIdentity
{
    public static string Fingerprint() => DeviceActivationRules.Fingerprint(MachineId());

    private static string MachineId()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            if (key?.GetValue("MachineGuid") is string guid && guid.Length > 0)
                return guid;
        }
        return Environment.MachineName;
    }
}
