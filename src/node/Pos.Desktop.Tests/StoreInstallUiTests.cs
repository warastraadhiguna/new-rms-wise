using System.Net;
using System.Windows.Controls;
using Pos.Desktop.Configuration;
using Pos.Desktop.Services;
using Pos.Desktop.ViewModels;
using Pos.Desktop.Views;
using Pos.Shared.Install;
using static Pos.Desktop.Tests.Wpf;

namespace Pos.Desktop.Tests;

/// <summary>Tugas 18c through real controls: Cari Server Toko (LAN search or typed address) and the version warning.</summary>
[Collection(WpfUiCollection.Name)]
public sealed class StoreInstallUiTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pos-desktop-" + Guid.NewGuid().ToString("N"));

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private sealed class FakeFinder : IServerFinder
    {
        public List<DiscoveredServer> Servers { get; } = [];
        public Dictionary<string, string> Problems { get; } = [];
        public List<string> Probed { get; } = [];
        public int Searches { get; private set; }

        public Task<IReadOnlyList<DiscoveredServer>> FindAsync(CancellationToken ct = default)
        {
            Searches++;
            return Task.FromResult<IReadOnlyList<DiscoveredServer>>(Servers.ToList());
        }

        public Task<string?> ProbeAsync(string url, CancellationToken ct = default)
        {
            Probed.Add(url);
            return Task.FromResult(Problems.GetValueOrDefault(url));
        }
    }

    [Fact]
    public void A_new_pc_without_settings_asks_for_the_server_instead_of_failing()
    {
        var result = new DesktopSettingsStore(SettingsPath).Load();

        Assert.True(result.NeedsServer);
        Assert.Null(result.Settings);
        Assert.Contains("\"node_service_url\": \"\"", File.ReadAllText(SettingsPath));
        Assert.True(new DesktopSettingsStore(SettingsPath).Load().NeedsServer);         // empty address too
    }

    [Fact]
    public void A_found_server_is_picked_tested_saved_and_the_other_settings_are_kept() => OnSta(() =>
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SettingsPath, """{"node_service_url":"","printer_name":"EPSON TM-T82","receipt_width":32}""");
        var store = new DesktopSettingsStore(SettingsPath);
        var finder = new FakeFinder();
        finder.Servers.Add(new DiscoveredServer("TK01", "Toko Satu", "http://192.168.1.10:5080/", "1.0.0"));
        var vm = new ServerSetupViewModel(finder, store.SaveServerUrl);
        var window = ShowOffScreen(new ServerSetupWindow { DataContext = vm });
        try
        {
            var list = Find<ListBox>(window, "ServerList");
            Assert.Single(list.Items);
            Assert.Equal("TK01 - Toko Satu (http://192.168.1.10:5080/)", ((DiscoveredServer)list.Items[0]).Text);
            Assert.Same(list.Items[0], list.SelectedItem);
            Assert.Contains("1 server ditemukan", Find<TextBlock>(window, "StatusText").Text);

            Click(Find<Button>(window, "UseButton"));

            Assert.Equal(["http://192.168.1.10:5080/"], finder.Probed);
            Assert.Equal("http://192.168.1.10:5080/", vm.ChosenUrl);
            var saved = store.Load().Settings!;
            Assert.Equal(("http://192.168.1.10:5080/", "EPSON TM-T82", 32), (saved.NodeServiceUrl, saved.PrinterName, saved.ReceiptWidth));
            Assert.False(window.IsVisible);                                    // done: the app continues
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Nothing_found_then_a_typed_address_is_completed_and_an_unreachable_one_is_explained() => OnSta(() =>
    {
        var store = new DesktopSettingsStore(SettingsPath);
        var finder = new FakeFinder();
        finder.Problems["http://192.168.1.99:5080/"] = "Node Service tidak dapat dihubungi di http://192.168.1.99:5080/.";
        var window = ShowOffScreen(new ServerSetupWindow { DataContext = new ServerSetupViewModel(finder, store.SaveServerUrl) });
        try
        {
            Assert.Contains("tidak ditemukan", Find<TextBlock>(window, "StatusText").Text);
            Assert.False(Find<Button>(window, "UseButton").IsEnabled);

            finder.Servers.Add(new DiscoveredServer("TK01", "Toko Satu", "http://192.168.1.10:5080/", "1.0.0"));
            Click(Find<Button>(window, "SearchButton"));
            Assert.Equal(2, finder.Searches);
            Assert.Single(Find<ListBox>(window, "ServerList").Items);

            var address = Find<TextBox>(window, "AddressBox");
            address.Text = "192.168.1.99";                                      // the typed address wins
            Click(Find<Button>(window, "UseButton"));
            Assert.Contains("tidak dapat dihubungi", Find<TextBlock>(window, "ErrorText").Text);
            Assert.True(window.IsVisible);
            Assert.False(File.Exists(SettingsPath));

            address.Text = "192.168.1.20";
            Click(Find<Button>(window, "UseButton"));
            Assert.Equal("http://192.168.1.20:5080/", store.Load().Settings!.NodeServiceUrl);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData("192.168.1.10", "http://192.168.1.10:5080/")]
    [InlineData("server-toko", "http://server-toko:5080/")]
    [InlineData("http://192.168.1.10:6000", "http://192.168.1.10:6000/")]
    [InlineData("http://192.168.1.10", "http://192.168.1.10/")]
    [InlineData("ftp://x", null)]
    [InlineData("::::", null)]
    public void Typed_addresses_are_completed(string text, string? url) => Assert.Equal(url, ServerSetupViewModel.Normalize(text));

    [Fact]
    public void The_login_warns_when_the_node_service_has_another_version() => OnSta(() =>
    {
        var api = new FakeNodeApi { ServerVersion = "1.1.0" };
        var window = ShowOffScreen(new LoginWindow { DataContext = new LoginViewModel(api, new SessionState(), new FakeNavigator(), "1.0.0") });
        try
        {
            DoEvents();
            Assert.True(Find<Border>(window, "VersionWarningBox").IsVisible);
            Assert.Contains("Perbarui PC kasir ini", Find<TextBlock>(window, "VersionWarningText").Text);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void The_same_version_or_an_unknown_one_shows_no_warning() => OnSta(() =>
    {
        foreach (var server in new[] { "1.0.0", null })
        {
            var api = new FakeNodeApi { ServerVersion = server };
            var window = ShowOffScreen(new LoginWindow { DataContext = new LoginViewModel(api, new SessionState(), new FakeNavigator(), "1.0.0") });
            try
            {
                DoEvents();
                Assert.False(Find<Border>(window, "VersionWarningBox").IsVisible);
            }
            finally
            {
                window.Close();
            }
        }
    });

    [Fact]
    public async Task The_client_reads_the_version_from_health_and_never_throws()
    {
        var server = new FakeServer();
        server.Reply(HttpStatusCode.OK, """{"status":"degraded","version":"1.2.0"}""");
        server.Throw(new HttpRequestException("down"));
        var client = new NodeApiClient(new HttpClient(server) { BaseAddress = new Uri("http://kasir-server:5080/") }, new SessionState(),
            new DesktopSettings("http://kasir-server:5080/"), Samples.Device());

        Assert.Equal("1.2.0", await client.GetServerVersionAsync());
        Assert.Null(await client.GetServerVersionAsync());
        Assert.Equal("/health", server.Requests[0].Request.RequestUri!.AbsolutePath);
    }
}
