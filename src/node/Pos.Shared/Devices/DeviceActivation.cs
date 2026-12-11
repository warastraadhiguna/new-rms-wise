using System.Security.Cryptography;
using System.Text;

namespace Pos.Shared.Devices;

public static class DeviceTypes
{
    public const string CashierPc = "CASHIER_PC";
    public const string AdminPc = "ADMIN_PC";

    public static readonly IReadOnlyList<string> Activatable = [CashierPc, AdminPc];

    public static string Text(string type) => type switch
    {
        CashierPc => "PC Kasir",
        AdminPc => "PC Admin",
        "ANDROID" => "Android",
        "NODE_SERVER" => "PC Server",
        _ => type,
    };
}

/// <summary>devices.status (written by HQ) and the state of an activation request.</summary>
public static class DeviceStatus
{
    /// <summary>Requested, HQ has not decided (no devices row yet).</summary>
    public const string Pending = "PENDING";

    public const string Active = "ACTIVE";
    public const string Rejected = "REJECTED";
    public const string Revoked = "REVOKED";

    /// <summary>The request's state from HQ's devices row (pulled), null = no decision yet.</summary>
    public static string Of(string? deviceStatus) => deviceStatus is null or Pending ? Pending : deviceStatus;

    public static string Text(string status) => status switch
    {
        Pending => "Menunggu persetujuan pusat",
        Active => "Aktif",
        Rejected => "Ditolak pusat",
        Revoked => "Dicabut pusat",
        _ => status,
    };
}

public sealed class DeviceActivationException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Device activation rules (no I/O). The PC proves it made a request with a random claim secret (only its SHA-256 is
/// stored); after HQ approves, the node issues ONE credential <c>&lt;device id&gt;.&lt;secret&gt;</c> (256-bit, base64url),
/// stores only its SHA-256 and compares in constant time. Every request to the Node Service carries the credential.
/// </summary>
public static class DeviceActivationRules
{
    public const string CredentialHeader = "X-Device-Credential";

    /// <summary>Sent with the credential on every request: this PC's fingerprint, as in its activation request.</summary>
    public const string FingerprintHeader = "X-Device-Fingerprint";
    public const int SecretBytes = 32;
    public const int MaxNameLength = 100;

    /// <exception cref="DeviceActivationException"><c>invalid_name</c>, <c>invalid_type</c>, <c>invalid_fingerprint</c>, <c>invalid_claim</c>.</exception>
    public static void CheckRequest(string? name, string? type, string? fingerprint, string? claimHash)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > MaxNameLength)
            throw new DeviceActivationException("invalid_name", $"Nama perangkat wajib diisi (maksimal {MaxNameLength} karakter).");
        if (type is null || !DeviceTypes.Activatable.Contains(type))
            throw new DeviceActivationException("invalid_type", "Jenis perangkat harus PC Kasir atau PC Admin.");
        if (string.IsNullOrWhiteSpace(fingerprint) || fingerprint.Length > 128)
            throw new DeviceActivationException("invalid_fingerprint", "Sidik jari perangkat tidak valid.");
        if (!IsHash(claimHash))
            throw new DeviceActivationException("invalid_claim", "Kode klaim aktivasi tidak valid.");
    }

    /// <summary>A new random secret (claim or credential), base64url without padding.</summary>
    public static string NewSecret() => Base64Url(RandomNumberGenerator.GetBytes(SecretBytes));

    /// <summary>Lower-case hex SHA-256 of the UTF-8 text.</summary>
    public static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    public static bool IsHash(string? value) => value is { Length: 64 } && value.All(c => char.IsAsciiHexDigitLower(c) || char.IsAsciiDigit(c));

    /// <summary>Constant-time comparison of a secret with a stored hash.</summary>
    public static bool Matches(string secret, string? storedHash) =>
        storedHash is not null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(secret)), Encoding.ASCII.GetBytes(storedHash));

    public static string Credential(Guid deviceId, string secret) => $"{deviceId:D}.{secret}";

    /// <returns>False when the text is not "&lt;uuid&gt;.&lt;secret&gt;".</returns>
    public static bool TryParse(string? credential, out Guid deviceId, out string secret)
    {
        deviceId = Guid.Empty;
        secret = "";
        if (string.IsNullOrWhiteSpace(credential))
            return false;
        var dot = credential.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == credential.Length - 1 || !Guid.TryParse(credential.AsSpan(0, dot), out deviceId))
            return false;
        secret = credential[(dot + 1)..];
        return secret.Length >= 32;
    }

    /// <summary>The PC's fingerprint: SHA-256 of its machine id (Windows MachineGuid), never the raw id.</summary>
    public static string Fingerprint(string machineId) => Hash("pos-device:" + machineId.Trim().ToLowerInvariant());

    /// <summary>The fingerprint a request carries equals the one recorded for the device (constant time).</summary>
    public static bool SameFingerprint(string? sent, string? recorded) =>
        IsHash(sent) && recorded is not null
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(sent!), Encoding.ASCII.GetBytes(recorded));

    /// <summary>This computer's fingerprint (Windows MachineGuid; the machine name elsewhere).</summary>
    public static string CurrentMachineFingerprint()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            if (key?.GetValue("MachineGuid") is string guid && guid.Length > 0)
                return Fingerprint(guid);
        }
        return Fingerprint(Environment.MachineName);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
