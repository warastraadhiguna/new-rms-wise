using System.Windows.Controls;
using System.Windows.Input;
using Pos.Desktop.Infrastructure;
using Pos.Desktop.Services;
using Pos.Desktop.ViewModels;
using Pos.Desktop.Views;
using static Pos.Desktop.Tests.Wpf;

namespace Pos.Desktop.Tests;

/// <summary>Menu Admin → Dokumen Gagal Sinkron through real controls: the list with HQ's reasons and "Kirim Ulang".</summary>
[Collection(WpfUiCollection.Name)]
public class FailedSyncUiTests
{
    private readonly FakeNodeApi _api = new();
    private readonly FakeDialogs _dialogs = new() { ConfirmAnswer = true };

    public FailedSyncUiTests()
    {
        _api.FailedOutbox.AddRange([
            Item(41, "SALE", "TK01-SL-202612-000007", "failed", "foreign_row: Baris sales milik dokumen atau node lain."),
            Item(42, "CASHIER_SHIFT", "TK01-SH-202612-000002", "waiting", "missing_reference: Data induk belum ada di pusat: perangkat 0193 (cashier_shifts.device_id)."),
        ]);
    }

    private static FailedOutboxItem Item(long id, string type, string number, string status, string error) =>
        new(id, type, Guid.CreateVersion7(), 1, number, new DateTime(2026, 12, 3, 2, 15, 0, DateTimeKind.Utc), 3, error, status,
            status == "failed" ? DateTime.UtcNow : null, status == "waiting" ? DateTime.UtcNow.AddMinutes(5) : null, "Asia/Jakarta");

    private static FailedSyncView View(MainWindow window)
    {
        DoEvents();
        return Assert.Single(VisualTreeSearch.Descendants<FailedSyncView>(window));
    }

    private MainViewModel Main(params string[] permissions)
    {
        var session = new SessionState();
        session.SetLogin(Samples.LoginWith(permissions));
        return new MainViewModel(session, new FormFactories(FailedSync: () => new FailedSyncViewModel(_api, _dialogs)));
    }

    [Fact]
    public void The_admin_menu_opens_the_list_and_kirim_ulang_queues_the_selected_document() => OnSta(() =>
    {
        var vm = Main("sync.manage");
        var window = ShowOffScreen(new MainWindow { DataContext = vm });
        try
        {
            var menu = Find<MenuItem>(window, "AdminMenu");
            Assert.True(menu.IsVisible);
            var item = Find<MenuItem>(window, "FailedSyncMenuItem");
            item.Command.Execute(item.CommandParameter);
            DoEvents();

            var form = Assert.IsType<FailedSyncViewModel>(vm.SelectedTab);
            form.Initialization.GetAwaiter().GetResult();
            DoEvents();
            var grid = Find<DataGrid>(View(window), "RowsGrid");
            Assert.Equal(2, grid.Items.Count);
            var first = (FailedSyncRow)grid.Items[0];
            Assert.Equal("Penjualan", first.DocTypeText);
            Assert.Equal("TK01-SL-202612-000007", first.NumberText);
            Assert.Equal("Ditolak pusat", first.StatusText);
            Assert.Equal("03/12/2026 09:15", first.TimeText);                   // branch time
            Assert.Contains("foreign_row", first.Reason);
            Assert.Equal("1 ditolak, 1 menunggu", Find<TextBlock>(View(window), "CountText").Text);

            grid.SelectedIndex = 1;
            DoEvents();
            Click(Find<Button>(View(window), "ResendButton"));
            Assert.Contains("resend:42", _api.Calls);
            Assert.Contains(_dialogs.Asked, a => a.StartsWith("confirm:Kirim ulang Shift Kasir TK01-SH-202612-000002", StringComparison.Ordinal));
            Assert.Equal("Antre dikirim", ((FailedSyncRow)grid.Items[1]).StatusText);
            Assert.False(Find<Button>(View(window), "ResendButton").IsEnabled);            // queued: nothing to resend
            Assert.Contains("diantrekan", Find<TextBlock>(View(window), "StatusText").Text);

            // F5 reloads from the Node Service.
            var grid2 = Find<DataGrid>(View(window), "RowsGrid");
            grid2.Focus();
            PressKey(grid2, Key.F5);
            Assert.Equal(2, _api.Calls.Count(c => c == "failed-outbox"));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Kirim_ulang_asks_first_and_does_nothing_when_cancelled() => OnSta(() =>
    {
        _dialogs.ConfirmAnswer = false;
        var vm = Main("sync.manage");
        var window = ShowOffScreen(new MainWindow { DataContext = vm });
        try
        {
            Find<MenuItem>(window, "FailedSyncMenuItem").Command.Execute(null);
            ((FailedSyncViewModel)vm.SelectedTab!).Initialization.GetAwaiter().GetResult();
            DoEvents();
            Click(Find<Button>(View(window), "ResendButton"));
            Assert.DoesNotContain(_api.Calls, c => c.StartsWith("resend:", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void The_admin_menu_is_hidden_without_sync_manage() => OnSta(() =>
    {
        var window = ShowOffScreen(new MainWindow { DataContext = Main("stock.view") });
        try
        {
            DoEvents();
            Assert.False(Find<MenuItem>(window, "AdminMenu").IsVisible);
        }
        finally
        {
            window.Close();
        }
    });
}
