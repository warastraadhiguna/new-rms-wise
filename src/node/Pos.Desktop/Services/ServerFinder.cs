using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Pos.Shared.Install;

namespace Pos.Desktop.Services;

/// <summary>Finds Node Services on the LAN ("Cari Server Toko").</summary>
public interface IServerFinder
{
    Task<IReadOnlyList<DiscoveredServer>> FindAsync(CancellationToken ct = default);

    /// <returns>Null when a Node Service answers at <paramref name="url"/>, else an Indonesian reason.</returns>
    Task<string?> ProbeAsync(string url, CancellationToken ct = default);
}

/// <summary>
/// UDP broadcast on <see cref="ServerDiscovery.Port"/> (local subnet; the server's firewall allows it for the Private
/// profile only) and to this PC itself (the PC Server runs the cashier app too); answers for <see cref="Wait"/>.
/// </summary>
public sealed class UdpServerFinder : IServerFinder
{
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);

    public async Task<IReadOnlyList<DiscoveredServer>> FindAsync(CancellationToken ct = default)
    {
        var found = new Dictionary<string, DiscoveredServer>();
        using var udp = new UdpClient(0) { EnableBroadcast = true };
        foreach (var target in new[] { IPAddress.Broadcast, IPAddress.Loopback })
        {
            try
            {
                await udp.SendAsync(ServerDiscovery.Request, new IPEndPoint(target, ServerDiscovery.Port), ct);
            }
            catch (SocketException)
            {
                // no network on that route: try the next
            }
        }
        using var window = CancellationTokenSource.CreateLinkedTokenSource(ct);
        window.CancelAfter(Wait);
        try
        {
            while (true)
            {
                var answer = await udp.ReceiveAsync(window.Token);
                if (ServerDiscovery.TryParseReply(answer.Buffer, answer.RemoteEndPoint.Address) is { } server)
                {
                    // The server PC answers on loopback and on its LAN address: prefer the LAN one for other PCs.
                    var key = server.NodeCode;
                    if (!found.TryGetValue(key, out var known) || known.Url.Contains("127.0.0.1", StringComparison.Ordinal))
                        found[key] = server;
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // the waiting time is over
        }
        catch (SocketException)
        {
            // e.g. ICMP port unreachable from loopback when no server runs here
        }
        return found.Values.OrderBy(s => s.NodeCode, StringComparer.Ordinal).ToList();
    }

    public async Task<string?> ProbeAsync(string url, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            using var response = await http.GetAsync(new Uri(new Uri(url), "health"), ct);
            return (int)response.StatusCode is >= 200 and < 600 && response.Content.Headers.ContentType?.MediaType == "application/json"
                ? null
                : $"Alamat {url} bukan Node Service.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException)
        {
            return ErrorMessages.Unreachable(url);
        }
    }
}
