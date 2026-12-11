using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Pos.IntegrationTests.Infrastructure;
using Pos.NodeService.Hosting;
using Pos.NodeService.Nodes;
using Pos.NodeService.Sync;
using Pos.Shared.Install;

namespace Pos.IntegrationTests;

/// <summary>
/// Tugas 18c: the "PC Server" installer's <c>configure</c> step against the real test MySQL (connection, InnoDB, utf8mb4,
/// HQ reachable, settings merged, token stored) and the LAN discovery answer.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class StoreInstallTests(DatabaseFixture db) : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pos-install-" + Guid.NewGuid().ToString("N"));

    private string SettingsPath => Path.Combine(_dir, "config", "appsettings.Local.json");

    private SyncTokenStore Tokens => new(Path.Combine(_dir, "keys", "sync-token.dat"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private StoreServerInput Input(string? password = null)
    {
        var cs = new MySqlConnectionStringBuilder(db.ConnectionString);
        return new StoreServerInput(cs.Server, (int)cs.Port, cs.UserID, password ?? cs.Password, cs.Database, "tk01",
            "http://127.0.0.1:8000", "pos_" + new string('t', 48), "MySQL84");
    }

    private sealed class Hq(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpClient Online(out Hq hq)
    {
        hq = new Hq(_ => new HttpResponseMessage(HttpStatusCode.OK));
        return new HttpClient(hq);
    }

    [DatabaseFact]
    public async Task Test_only_checks_mysql_and_hq_and_writes_nothing()
    {
        if (new MySqlConnectionStringBuilder(db.ConnectionString).UserID.Equals("root", StringComparison.OrdinalIgnoreCase))
            return;                                                    // the installer refuses root; the test DB user is pos_app
        var result = await new StoreConfigurator(Online(out var hq)).RunAsync(Input(), testOnly: true, SettingsPath, Tokens, CancellationToken.None);

        Assert.True(result.Success, result.ToText());
        Assert.Equal(["http://127.0.0.1:8000/up"], hq.Asked);
        Assert.False(File.Exists(SettingsPath));
        Assert.False(File.Exists(Tokens.Path));
    }

    [DatabaseFact]
    public async Task Configure_writes_the_machine_settings_keeps_other_keys_and_stores_the_token()
    {
        if (new MySqlConnectionStringBuilder(db.ConnectionString).UserID.Equals("root", StringComparison.OrdinalIgnoreCase))
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        await File.WriteAllTextAsync(SettingsPath, """{"Backup":{"MysqldumpPath":"D:\\mysql\\bin\\mysqldump.exe"},"Node":{"Code":"OLD"}}""");

        var result = await new StoreConfigurator(Online(out _)).RunAsync(Input(), testOnly: false, SettingsPath, Tokens, CancellationToken.None);

        Assert.True(result.Success, result.ToText());
        var settings = new ConfigurationBuilder().AddJsonFile(SettingsPath).Build();
        Assert.Equal("TK01", settings["Node:Code"]);
        Assert.Equal("http://127.0.0.1:8000", settings["Sync:HqUrl"]);
        Assert.Equal("MySQL84", settings["Install:MySqlService"]);                          // for install-service.ps1 on a reinstall
        Assert.Equal(@"D:\mysql\bin\mysqldump.exe", settings["Backup:MysqldumpPath"]);       // kept (upgrade / second run)
        var written = new MySqlConnectionStringBuilder(settings.GetConnectionString("Pos")!);
        var expected = new MySqlConnectionStringBuilder(db.ConnectionString);
        Assert.Equal((expected.Database, expected.UserID, expected.Password), (written.Database, written.UserID, written.Password));
        Assert.Equal("pos_" + new string('t', 48), Tokens.Load());
        Assert.DoesNotContain("pos_tttt", await File.ReadAllTextAsync(SettingsPath));        // the token only in the DPAPI file
    }

    [DatabaseFact]
    public async Task A_wrong_password_stops_the_installer_and_an_offline_hq_is_only_a_warning()
    {
        if (new MySqlConnectionStringBuilder(db.ConnectionString).UserID.Equals("root", StringComparison.OrdinalIgnoreCase))
            return;
        var offline = new HttpClient(new Hq(_ => throw new HttpRequestException("no route")));

        var wrong = await new StoreConfigurator(offline).RunAsync(Input("salah-" + Guid.NewGuid()), testOnly: false, SettingsPath, Tokens, CancellationToken.None);
        Assert.False(wrong.Success);
        Assert.Contains("Tidak bisa tersambung ke MySQL", wrong.ToText());
        Assert.False(File.Exists(SettingsPath));

        var noInternet = await new StoreConfigurator(offline).RunAsync(Input(), testOnly: true, SettingsPath, Tokens, CancellationToken.None);
        Assert.True(noInternet.Success);
        Assert.Contains(noInternet.Warnings, w => w.Contains("tidak bisa dihubungi", StringComparison.Ordinal));
        Assert.StartsWith("WARNING: ", noInternet.ToText());
    }

    [Fact]
    public async Task Invalid_input_is_refused_before_touching_anything()
    {
        var input = new StoreServerInput("", 0, "root", "", "pos-x", "TK 01", "ftp://x", "abc");
        var result = await new StoreConfigurator(new HttpClient(new Hq(_ => throw new InvalidOperationException("not asked"))))
            .RunAsync(input, testOnly: false, SettingsPath, Tokens, CancellationToken.None);

        Assert.False(result.Success);
        Assert.True(result.Errors.Count >= 6);
        Assert.All(result.ToText().Split(Environment.NewLine), l => Assert.StartsWith("ERROR: ", l));
    }

    [DatabaseFact]
    public async Task The_node_answers_a_lan_discovery_broadcast_with_its_code_and_port()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Discovery:Port"] = "0", ["Urls"] = "http://0.0.0.0:5099",
        }).Build();
        using var responder = new DiscoveryResponder(config, new NodeIdentity(db.Factory, "TK01"), NullLogger<DiscoveryResponder>.Instance);
        await responder.StartAsync(CancellationToken.None);
        try
        {
            var port = await responder.BoundPort.WaitAsync(TimeSpan.FromSeconds(5));
            using var udp = new UdpClient(0);
            await udp.SendAsync(System.Text.Encoding.UTF8.GetBytes("HELLO"), new IPEndPoint(IPAddress.Loopback, port));    // ignored
            await udp.SendAsync(ServerDiscovery.Request, new IPEndPoint(IPAddress.Loopback, port));
            var answer = await udp.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(5));

            var found = ServerDiscovery.TryParseReply(answer.Buffer, answer.RemoteEndPoint.Address);
            Assert.NotNull(found);
            Assert.Equal(("TK01", "http://127.0.0.1:5099/"), (found.NodeCode, found.Url));
            Assert.Equal(Pos.NodeService.Sync.OutboxPusher.AppVersion, found.Version);
        }
        finally
        {
            await responder.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData("http://0.0.0.0:5080", 5080)]
    [InlineData("http://*:6000;https://*:6001", 6000)]
    [InlineData("", 5080)]
    public void The_http_port_comes_from_urls(string urls, int port) => Assert.Equal(port, DiscoveryResponder.HttpPort(urls));

    [Fact]
    public void Installer_settings_live_outside_the_program_folder()
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        Assert.Equal(Path.Combine(programData, "PosNodeService", "config", "appsettings.Local.json"), ServiceHosting.LocalSettingsPath);
    }
}
