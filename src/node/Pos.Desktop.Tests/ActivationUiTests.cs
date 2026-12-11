using System.Net;
using System.Windows.Controls;
using Pos.Desktop.Infrastructure;
using Pos.Desktop.Configuration;
using Pos.Desktop.Services;
using Pos.Desktop.ViewModels;
using Pos.Desktop.Views;
using Pos.Shared.Devices;
using static Pos.Desktop.Tests.Wpf;

namespace Pos.Desktop.Tests;

/// <summary>
/// Aktivasi Perangkat (18b) through real controls: the request with the PC's name, type, fingerprint and claim hash,
/// Periksa Status until HQ approved (credential stored, login opens), rejection, and a device HQ revoked.
/// </summary>
[Collection(WpfUiCollection.Name)]
public class ActivationUiTests
{
    private readonly FakeNodeApi _api = new();
    private readonly FakeNavigator _navigator = new();
    private readonly MemoryDeviceStore _store = new();
    private readonly ManualTicks _ticks = new();

    private ActivationViewModel Vm(DeviceState? device = null)
    {
        // As in the app (created by the navigator on the UI thread): checks continue on the dispatcher.
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        return new(_api, device ?? new DeviceState(_store, new string('f', 64)), _navigator, null, "KASIR-01", "1.2.0", _ticks.WaitAsync);
    }

    /// <summary>The 10-second wait between automatic checks, released by the test.</summary>
    private sealed class ManualTicks
    {
        private TaskCompletionSource? _next;

        public int Waits { get; private set; }

        public Task WaitAsync(CancellationToken ct)
        {
            Waits++;
            _next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => _next.TrySetCanceled());
            return _next.Task;
        }

        public void Tick()
        {
            _next!.SetResult();
            DoEvents();
        }
    }

    private static DeviceActivationStatus Status(Guid id, string status, string? credential = null, string? notes = null) =>
        new(id, "Kasir Depan", "CASHIER_PC", status, DeviceStatus.Text(status), status == "PENDING" ? null : Samples.DeviceId, notes,
            credential, credential is not null, DateTime.UtcNow);

    [Fact]
    public void Sends_the_request_then_periksa_status_stores_the_credential_and_opens_the_login() => OnSta(() =>
    {
        var vm = Vm();
        var window = ShowOffScreen(new ActivationWindow { DataContext = vm });
        try
        {
            var name = Find<TextBox>(window, "NameBox");
            Assert.Equal("KASIR-01", name.Text);                         // default: the computer name
            Assert.False(Find<Button>(window, "CheckButton").IsVisible);
            name.Text = "Kasir Depan";
            var type = Find<ComboBox>(window, "TypeBox");
            Assert.Equal(["PC Kasir", "PC Admin"], type.Items.Cast<DeviceTypeOption>().Select(t => t.Text));
            type.SelectedIndex = 1;

            Click(Find<Button>(window, "SendButton"));

            var sent = Assert.Single(_api.ActivationRequests);
            Assert.Equal(("Kasir Depan", "ADMIN_PC", new string('f', 64), "KASIR-01", "1.2.0"),
                (sent.Name, sent.Type, sent.Fingerprint, sent.MachineName, sent.AppVersion));
            var pending = _store.Data.Pending!;
            Assert.Equal(sent.Id, pending.Id);
            Assert.Equal(DeviceActivationRules.Hash(pending.Claim), sent.ClaimHash);      // the claim itself never leaves the PC
            Assert.Contains("terkirim", Find<TextBlock>(window, "StatusText").Text);
            DoEvents();
            Assert.True(Find<Button>(window, "CheckButton").IsVisible);

            // Still waiting for HQ.
            Click(Find<Button>(window, "CheckButton"));
            Assert.Contains("Menunggu persetujuan", Find<TextBlock>(window, "StatusText").Text);
            Assert.Empty(_navigator.Shown);

            // HQ approved: the node hands the credential over once.
            string? claimSent = null;
            _api.OnCheckActivation = (id, claim) =>
            {
                claimSent = claim;
                return Status(id, "ACTIVE", Samples.Credential);
            };
            Click(Find<Button>(window, "CheckButton"));

            Assert.Equal(pending.Claim, claimSent);
            Assert.Equal(Samples.Credential, _store.Data.Credential);
            Assert.Null(_store.Data.Pending);
            Assert.Equal(["login"], _navigator.Shown);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void A_pending_request_survives_a_restart_and_a_rejection_lets_the_pc_ask_again() => OnSta(() =>
    {
        var pending = new PendingActivation(Guid.CreateVersion7(), DeviceActivationRules.NewSecret(), "Kasir Belakang", "CASHIER_PC");
        _store.Save(new DeviceIdentityData(null, pending));
        _api.OnCheckActivation = (id, _) => Status(id, "REJECTED", notes: "Nama tidak sesuai");
        var window = ShowOffScreen(new ActivationWindow { DataContext = Vm() });
        try
        {
            Assert.Equal("Kasir Belakang", Find<TextBox>(window, "NameBox").Text);
            Assert.True(Find<Button>(window, "CheckButton").IsVisible);

            Click(Find<Button>(window, "CheckButton"));

            Assert.Contains($"check-activation:{pending.Id}", _api.Calls);
            Assert.Contains("ditolak pusat: Nama tidak sesuai", Find<TextBlock>(window, "ErrorText").Text);
            Assert.Null(_store.Data.Pending);
            DoEvents();
            Assert.False(Find<Button>(window, "CheckButton").IsVisible);
            Assert.Empty(_navigator.Shown);

            Find<TextBox>(window, "NameBox").Text = "Kasir 2";
            Click(Find<Button>(window, "SendButton"));
            Assert.Equal("Kasir 2", Assert.Single(_api.ActivationRequests).Name);
            Assert.NotEqual(pending.Id, _store.Data.Pending!.Id);                   // a new request
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void While_waiting_the_status_is_checked_every_10_seconds_and_approval_opens_the_login_by_itself() => OnSta(() =>
    {
        Assert.Equal(TimeSpan.FromSeconds(10), ActivationViewModel.PollInterval);
        var window = ShowOffScreen(new ActivationWindow { DataContext = Vm() });
        try
        {
            Assert.Equal(0, _ticks.Waits);                                     // nothing to wait for yet
            Find<TextBox>(window, "NameBox").Text = "Kasir 1";
            Click(Find<Button>(window, "SendButton"));
            var pending = _store.Data.Pending!;
            Assert.Equal(1, _ticks.Waits);

            _ticks.Tick();                                                     // 10 s later: still pending
            Assert.Single(_api.Calls, c => c == $"check-activation:{pending.Id}");
            Assert.Contains("Menunggu persetujuan", Find<TextBlock>(window, "StatusText").Text);
            Assert.Empty(_navigator.Shown);

            _api.OnCheckActivation = (id, _) => Status(id, "ACTIVE", Samples.Credential);
            _ticks.Tick();                                                     // approved meanwhile: no button pressed

            Assert.Equal(Samples.Credential, _store.Data.Credential);
            Assert.Equal(["login"], _navigator.Shown);
            Assert.Equal(2, _ticks.Waits);                                     // and the checks stop
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void An_automatic_check_shows_the_rejection_reason_and_stops() => OnSta(() =>
    {
        _store.Save(new DeviceIdentityData(null, new PendingActivation(Guid.CreateVersion7(), DeviceActivationRules.NewSecret(), "Kasir 3", "CASHIER_PC")));
        _api.OnCheckActivation = (id, _) => Status(id, "REJECTED", notes: "PC pribadi");
        var window = ShowOffScreen(new ActivationWindow { DataContext = Vm() });
        try
        {
            Assert.Equal(1, _ticks.Waits);                                     // a pending request from before the restart
            _ticks.Tick();

            Assert.Contains("ditolak pusat: PC pribadi", Find<TextBlock>(window, "ErrorText").Text);
            Assert.Equal(1, _ticks.Waits);
            Assert.Empty(_navigator.Shown);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Closing_the_window_stops_the_automatic_checks() => OnSta(() =>
    {
        _store.Save(new DeviceIdentityData(null, new PendingActivation(Guid.CreateVersion7(), DeviceActivationRules.NewSecret(), "Kasir 4", "CASHIER_PC")));
        var window = ShowOffScreen(new ActivationWindow { DataContext = Vm() });
        window.Close();
        DoEvents();

        Assert.DoesNotContain(_api.Calls, c => c.StartsWith("check-activation", StringComparison.Ordinal));
        Assert.Equal(1, _ticks.Waits);
    });

    [Fact]
    public void An_empty_name_is_refused_before_calling_the_node() => OnSta(() =>
    {
        var window = ShowOffScreen(new ActivationWindow { DataContext = Vm() });
        try
        {
            Find<TextBox>(window, "NameBox").Text = "  ";
            Click(Find<Button>(window, "SendButton"));

            Assert.Contains("nama perangkat", Find<TextBlock>(window, "ErrorText").Text);
            Assert.Empty(_api.ActivationRequests);
            Assert.Null(_store.Data.Pending);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void A_revoked_device_is_refused_at_login_with_a_clear_message_and_goes_back_to_activation() => OnSta(() =>
    {
        // The real HTTP client against a node that already pulled HQ's revocation.
        var server = new FakeServer();
        server.Reply(HttpStatusCode.OK, """{"status":"ok","version":"1.0.0"}""");                  // /health (version check)
        server.Reply(HttpStatusCode.Forbidden, """{"code":"device_revoked","detail":"Perangkat ini sudah dicabut oleh pusat."}""");
        var store = new MemoryDeviceStore(new DeviceIdentityData(Samples.Credential, null));
        var device = new DeviceState(store);
        var rejected = 0;
        device.Rejected += (_, _) => rejected++;
        var session = new SessionState();
        var api = new NodeApiClient(new HttpClient(server) { BaseAddress = new Uri("http://kasir-server:5080/") }, session,
            new DesktopSettings("http://kasir-server:5080/"), device);
        var login = ShowOffScreen(new LoginWindow { DataContext = new LoginViewModel(api, session, _navigator, "1.0.0") });
        DoEvents();
        try
        {
            Find<TextBox>(login, "UsernameBox").Text = "kasir1";
            Find<PasswordBox>(login, "PasswordInput").Password = "kasir123";
            Click(Find<Button>(login, "LoginButton"));

            Assert.Equal("/api/v1/auth/login", server.Requests[1].Request.RequestUri!.AbsolutePath);
            Assert.Equal(Samples.Credential, server.Requests[1].Request.Headers.GetValues("X-Device-Credential").Single());
            Assert.Contains("dicabut oleh pusat", Find<TextBlock>(login, "ErrorText").Text);
            Assert.Equal(1, rejected);
            Assert.Null(store.Data.Credential);                                 // forgotten: it will never work again
        }
        finally
        {
            login.Close();
        }

        // The activation screen the app opens explains why.
        var window = ShowOffScreen(new ActivationWindow { DataContext = Vm(device) });           // (fingerprint of this PC)
        try
        {
            Assert.Contains("dicabut oleh pusat", Find<TextBlock>(window, "ErrorText").Text);
            Assert.False(Find<Button>(window, "CheckButton").IsVisible);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void The_admin_menu_lists_the_device_requests_with_hq_decision() => OnSta(() =>
    {
        _api.DeviceActivations.AddRange([
            new DeviceActivationItem(Guid.CreateVersion7(), "Kasir 2", "CASHIER_PC", "PC Kasir", "KASIR-02", "1.2.0",
                new DateTime(2026, 12, 11, 2, 0, 0, DateTimeKind.Utc), "PENDING", "Menunggu persetujuan pusat", null, null, false, "Asia/Jakarta"),
            new DeviceActivationItem(Guid.CreateVersion7(), "Kasir 1", "CASHIER_PC", "PC Kasir", "KASIR-01", null,
                new DateTime(2026, 12, 10, 2, 0, 0, DateTimeKind.Utc), "REVOKED", "Dicabut", Samples.DeviceId, "PC hilang", true, "Asia/Jakarta"),
        ]);
        var session = new SessionState();
        session.SetLogin(Samples.LoginWith("device.view"));
        var vm = new MainViewModel(session, new FormFactories(Devices: () => new DeviceListViewModel(_api)));
        var window = ShowOffScreen(new MainWindow { DataContext = vm });
        try
        {
            Assert.True(Find<MenuItem>(window, "AdminMenu").IsVisible);
            Assert.Equal(System.Windows.Visibility.Collapsed, Find<MenuItem>(window, "FailedSyncMenuItem").Visibility);
            var item = Find<MenuItem>(window, "DevicesMenuItem");
            Assert.Equal(System.Windows.Visibility.Visible, item.Visibility);
            item.Command.Execute(item.CommandParameter);
            DoEvents();

            var form = Assert.IsType<DeviceListViewModel>(vm.SelectedTab);
            form.Initialization.GetAwaiter().GetResult();
            DoEvents();
            var view = Assert.Single(VisualTreeSearch.Descendants<DeviceListView>(window));
            var grid = Find<DataGrid>(view, "RowsGrid");
            Assert.Equal(2, grid.Items.Count);
            var first = (DeviceListRow)grid.Items[0];
            Assert.Equal(("11/12/2026 09:00", "KASIR-02 (v1.2.0)", "Menunggu persetujuan pusat"), (first.TimeText, first.MachineText, first.StatusText));
            Assert.Equal(("Dicabut", "PC hilang"), (((DeviceListRow)grid.Items[1]).StatusText, ((DeviceListRow)grid.Items[1]).Notes));
            Assert.Equal("1 menunggu, 0 aktif", Find<TextBlock>(view, "CountText").Text);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Without_device_view_the_menu_item_is_hidden() => OnSta(() =>
    {
        var session = new SessionState();
        session.SetLogin(Samples.LoginWith("sale.create"));
        var window = ShowOffScreen(new MainWindow { DataContext = new MainViewModel(session, new FormFactories(Devices: () => new DeviceListViewModel(_api))) });
        try
        {
            Assert.False(Find<MenuItem>(window, "AdminMenu").IsVisible);
        }
        finally
        {
            window.Close();
        }
    });
}
