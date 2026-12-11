using System.Net;
using System.Net.Sockets;
using Pos.NodeService.Nodes;
using Pos.Shared.Install;

namespace Pos.NodeService.Hosting;

/// <summary>
/// Answers "where is the PC Server?" broadcasts from cashier PCs on the LAN (UDP <c>Discovery:Port</c>, default
/// <see cref="ServerDiscovery.Port"/>; the installer opens it for the Private profile and the local subnet only) with the
/// node code, name, HTTP port and version. <c>Discovery:Enabled</c> = false switches it off (tests).
/// </summary>
public sealed class DiscoveryResponder(IConfiguration configuration, NodeIdentity nodeIdentity, ILogger<DiscoveryResponder> logger)
    : BackgroundService
{
    private readonly TaskCompletionSource<int> _bound = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The UDP port actually listened on (port 0 in tests = any free port).</summary>
    public Task<int> BoundPort => _bound.Task;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Discovery:Enabled", true))
        {
            _bound.TrySetResult(0);
            return;
        }
        UdpClient udp;
        try
        {
            udp = new UdpClient(new IPEndPoint(IPAddress.Any, configuration.GetValue("Discovery:Port", ServerDiscovery.Port)));
        }
        catch (SocketException ex)
        {
            logger.LogWarning("LAN discovery is off: UDP port cannot be opened ({Error}).", ex.Message);
            _bound.TrySetResult(0);
            return;
        }
        using (udp)
        {
            _bound.TrySetResult(((IPEndPoint)udp.Client.LocalEndPoint!).Port);
            var httpPort = HttpPort(configuration["Urls"] ?? ServiceHosting.DefaultUrls);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var request = await udp.ReceiveAsync(stoppingToken);
                    if (!ServerDiscovery.IsRequest(request.Buffer))
                        continue;
                    var node = await nodeIdentity.GetAsync(stoppingToken);
                    var reply = ServerDiscovery.Reply(node.Code, node.Name, httpPort, Sync.OutboxPusher.AppVersion);
                    await udp.SendAsync(reply, request.RemoteEndPoint, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is SocketException or InvalidOperationException or MySqlConnector.MySqlException)
                {
                    logger.LogDebug("Discovery request not answered: {Error}", ex.Message);       // e.g. node not configured yet
                }
            }
        }
    }

    /// <summary>The port of the first URL in <c>Urls</c> ("http://0.0.0.0:5080;…"), 5080 when none.</summary>
    public static int HttpPort(string urls)
    {
        var first = urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        first = first.Replace("://*", "://localhost", StringComparison.Ordinal).Replace("://+", "://localhost", StringComparison.Ordinal);
        return Uri.TryCreate(first, UriKind.Absolute, out var uri) ? uri.Port : 5080;
    }
}
