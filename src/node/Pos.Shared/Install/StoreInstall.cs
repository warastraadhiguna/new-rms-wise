using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pos.Shared.Install;

/// <summary>
/// What the "PC Server" installer page asks (Tugas 18c): MySQL connection, node code, HQ URL and sync token, and the
/// Windows service name of MySQL (kept in the settings so a reinstall makes the Node Service depend on it again).
/// The installer passes it as a JSON file (snake_case) to <c>Pos.NodeService configure</c>.
/// </summary>
public sealed record StoreServerInput(
    string MysqlHost, int MysqlPort, string MysqlUser, string MysqlPassword, string Database, string NodeCode, string HqUrl,
    string SyncToken, string? MysqlService = null)
{
    public const string TokenPrefix = "pos_";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static StoreServerInput Parse(string json) =>
        JsonSerializer.Deserialize<StoreServerInput>(json, Json) ?? throw new JsonException("Isian installer kosong.");

    /// <summary>Normalised copy: trimmed, node code upper case, HQ URL without the trailing slash.</summary>
    public StoreServerInput Normalized() => this with
    {
        MysqlHost = (MysqlHost ?? "").Trim(), MysqlUser = (MysqlUser ?? "").Trim(), Database = (Database ?? "").Trim(),
        NodeCode = (NodeCode ?? "").Trim().ToUpperInvariant(), HqUrl = (HqUrl ?? "").Trim().TrimEnd('/'), SyncToken = (SyncToken ?? "").Trim(),
        MysqlPassword = MysqlPassword ?? "", MysqlService = string.IsNullOrWhiteSpace(MysqlService) ? null : MysqlService.Trim(),
    };

    /// <summary>Every problem, in Indonesian (shown in the installer); empty = valid.</summary>
    public IReadOnlyList<string> Problems()
    {
        var x = Normalized();
        var problems = new List<string>();
        if (x.MysqlHost.Length == 0)
            problems.Add("Alamat MySQL wajib diisi (biasanya localhost).");
        if (x.MysqlPort is < 1 or > 65535)
            problems.Add("Port MySQL harus 1..65535 (biasanya 3306).");
        if (x.MysqlUser.Length == 0)
            problems.Add("User MySQL wajib diisi (user aplikasi, bukan root).");
        else if (x.MysqlUser.Equals("root", StringComparison.OrdinalIgnoreCase))
            problems.Add("Jangan memakai user root; buat user aplikasi (lihat panduan).");
        if (!Regex.IsMatch(x.Database, "^[A-Za-z0-9_]{1,64}$"))
            problems.Add("Nama database hanya huruf, angka, dan garis bawah (misalnya pos_tk01).");
        if (!Regex.IsMatch(x.NodeCode, "^[A-Z0-9]{1,10}$"))
            problems.Add("Kode node hanya huruf dan angka, maksimal 10 (misalnya TK01), sama dengan di pusat.");
        if (!Uri.TryCreate(x.HqUrl, UriKind.Absolute, out var hq) || hq.Scheme is not ("http" or "https"))
            problems.Add("URL pusat harus alamat http/https (misalnya https://pusat.contoh.com).");
        else if (hq.Scheme == "http" && !IsLocal(hq))
            problems.Add("URL pusat lewat internet wajib https.");
        if (x.MysqlService is { } service && !Regex.IsMatch(service, "^[A-Za-z0-9_.-]{1,80}$"))
            problems.Add("Nama layanan MySQL hanya huruf, angka, titik, garis bawah, dan tanda minus (misalnya MySQL84).");
        if (!x.SyncToken.StartsWith(TokenPrefix, StringComparison.Ordinal) || x.SyncToken.Length < TokenPrefix.Length + 20)
            problems.Add("Token sinkron diawali pos_ (salin dari pusat: Toko & Gudang → node → Buat token sinkron).");
        return problems;
    }

    private static bool IsLocal(Uri uri) =>
        uri.IsLoopback || (IPAddress.TryParse(uri.Host, out var ip) && IsPrivate(ip));

    private static bool IsPrivate(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168));
    }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{MysqlUser}@{MysqlHost}:{MysqlPort}/{Database}, node {NodeCode}, HQ {HqUrl}");  // never the secrets
}

/// <summary>
/// Finding the PC Server on the LAN: a cashier PC broadcasts <see cref="Request"/> on UDP <see cref="Port"/>; every
/// Node Service answers with its node and HTTP port. Only the local subnet (firewall rule like the HTTP port).
/// </summary>
public static class ServerDiscovery
{
    public const int Port = 5081;

    public static readonly byte[] Request = "POS-DISCOVER/1"u8.ToArray();

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static bool IsRequest(ReadOnlySpan<byte> data) => data.SequenceEqual(Request);

    public static byte[] Reply(string nodeCode, string nodeName, int httpPort, string version) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Answer("pos-node", nodeCode, nodeName, httpPort, version), Json));

    /// <returns>Null for anything that is not a Node Service answer.</returns>
    public static DiscoveredServer? TryParseReply(ReadOnlySpan<byte> data, IPAddress from)
    {
        try
        {
            var answer = JsonSerializer.Deserialize<Answer>(data, Json);
            if (answer is not { Kind: "pos-node" } || answer.HttpPort is < 1 or > 65535 || string.IsNullOrWhiteSpace(answer.NodeCode))
                return null;
            var host = from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from;
            var url = new UriBuilder("http", host.ToString(), answer.HttpPort, "/").Uri.AbsoluteUri;
            return new DiscoveredServer(answer.NodeCode, answer.NodeName ?? "", url, answer.Version ?? "");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Answer(string Kind, string NodeCode, string? NodeName, int HttpPort, string? Version);
}

/// <param name="Url">Node Service base address, ending with '/'.</param>
public sealed record DiscoveredServer(string NodeCode, string NodeName, string Url, string Version)
{
    public string Text => $"{NodeCode} - {NodeName} ({Url})";
}

/// <summary>The cashier app and the Node Service are installed from the same installer and must have the same version.</summary>
public static class AppVersions
{
    /// <returns>Null when they match (major.minor.patch), else an Indonesian warning for the cashier.</returns>
    public static string? MismatchWarning(string clientVersion, string? serverVersion)
    {
        if (string.IsNullOrWhiteSpace(serverVersion) || !Version.TryParse(serverVersion, out var server)
            || !Version.TryParse(clientVersion, out var client))
            return null;
        if (Normalize(client) == Normalize(server))
            return null;
        var update = Normalize(client) < Normalize(server) ? "PC kasir ini" : "PC Server";
        return $"Versi aplikasi kasir ({Text(client)}) berbeda dengan Node Service ({Text(server)}). " +
               $"Perbarui {update} dengan installer versi terbaru agar tidak terjadi kesalahan.";
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    private static string Text(Version v) => Normalize(v).ToString(3);
}
