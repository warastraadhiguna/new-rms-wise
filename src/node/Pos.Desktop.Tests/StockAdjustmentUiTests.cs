using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pos.Desktop.Services;
using Pos.Desktop.ViewModels;
using Pos.Desktop.Views;
using static Pos.Desktop.Tests.Wpf;

namespace Pos.Desktop.Tests;

/// <summary>Menu Stok → Penyesuaian Stok through real controls and keys (Tugas 16c).</summary>
[Collection(WpfUiCollection.Name)]
public class StockAdjustmentUiTests
{
    private static readonly AdjustmentOption Display = new(Guid.CreateVersion7(), "DISPLAY", "Display");
    private static readonly AdjustmentOption Rusak = new(Guid.CreateVersion7(), "", "Barang rusak");
    private static readonly ProductItem Susu = Samples.Product(Guid.CreateVersion7(), "SUSU01", "Susu UHT", 6000m, barcode: "SUSU777") with { TrackExpiry = true };

    private readonly FakeNodeApi _api = new();
    private readonly FakeDialogs _dialogs = new() { ConfirmAnswer = true };
    private readonly FakePrinter _printer = new();

    public StockAdjustmentUiTests()
    {
        _api.Catalog.AddRange([Samples.Amplop, Samples.Kantong, Susu]);
        _api.AdjustmentOptions = new StockAdjustmentOptions([Display], [Rusak], 10m);
    }

    private void WithForm(Action<StockAdjustmentView, StockAdjustmentViewModel> test) => OnSta(() =>
    {
        var vm = new StockAdjustmentViewModel(_api, _dialogs, Receipts.Service(_api, _dialogs, _printer), (_, _) => Task.CompletedTask);
        var view = new StockAdjustmentView { DataContext = vm };
        var window = Host(view);
        try
        {
            vm.Initialization.GetAwaiter().GetResult();
            DoEvents();
            Find<ComboBox>(view, "ReasonBox").SelectedItem = Rusak;
            test(view, vm);
        }
        finally
        {
            window.Close();
        }
    });

    private static UIElement Focused(DependencyObject scope) =>
        (UIElement)FocusManager.GetFocusedElement(FocusManager.GetFocusScope(scope))!;

    private static void Scan(StockAdjustmentView view, string code, string qty)
    {
        Find<TextBox>(view, "QtyBox").Text = qty;
        var search = Find<TextBox>(view, "SearchBox");
        search.Text = code;
        PressKey(search, Key.Enter);
        DoEvents();
    }

    [Fact]
    public void Scan_signed_quantities_then_f6_saves_and_prints_the_bukti() => WithForm((view, vm) =>
    {
        Find<TextBox>(view, "NotesBox").Text = "Kemasan bocor";
        Scan(view, Samples.Kantong.Barcode!, "-3");
        Scan(view, "13589", "2");
        var grid = Find<DataGrid>(view, "LinesGrid");
        Assert.Equal(["-3", "+2"], grid.Items.Cast<AdjustmentLineItem>().Select(l => l.QtyText));
        Assert.Contains("Lebih dari 10", Find<TextBlock>(view, "LimitText").Text);

        PressKey(Find<TextBox>(view, "SearchBox"), Key.F6);

        var request = Assert.Single(_api.AdjustmentRequests);
        Assert.Equal((Display.Id, Rusak.Id, "Kemasan bocor"), (request.LocationId, request.ReasonId, request.Notes));
        Assert.Equal([-3m, 2m], request.Lines.Select(l => l.Qty));
        Assert.Contains("Penyesuaian TK01-PS-202612-000001", Assert.Single(_printer.Jobs).Document);
        Assert.Contains("TK01-PS-202612-000001 tersimpan", Find<TextBlock>(view, "InfoText").Text);
        Assert.Empty(grid.Items.Cast<object>());
    });

    [Fact]
    public void Keterangan_is_required_and_shift_del_removes_a_line() => WithForm((view, vm) =>
    {
        Scan(view, "5113", "-1");
        Scan(view, "13589", "-1");
        PressKey(Find<TextBox>(view, "SearchBox"), Key.F6);
        Assert.Empty(_api.AdjustmentRequests);
        Assert.Equal("Keterangan wajib diisi.", Find<TextBlock>(view, "StatusText").Text);
        Assert.True(HasFocus(Find<TextBox>(view, "NotesBox")));

        var grid = Find<DataGrid>(view, "LinesGrid");
        grid.SelectedIndex = 0;
        DoEvents();
        view.InputBindings.OfType<KeyBinding>().Single(b => b.Key == Key.Delete && b.Modifiers == ModifierKeys.Shift).Command.Execute(null);
        DoEvents();
        Assert.Equal(["13589"], grid.Items.Cast<AdjustmentLineItem>().Select(l => l.Code));
    });

    [Fact]
    public void Above_the_limit_the_line_is_marked_and_f6_asks_a_supervisor() => WithForm((view, vm) =>
    {
        _api.RefuseAdjustmentAbove = 10m;
        _dialogs.Supervisor = new SupervisorCredentials("spv", "rahasia");
        _api.OnApprove = (action, _, _) => new ApprovalResult("tok-ps", action, DateTime.UtcNow.AddMinutes(2), new UserInfo(Guid.CreateVersion7(), "spv", "Supervisor"));
        Find<TextBox>(view, "NotesBox").Text = "Dicuri";
        Scan(view, "5113", "-11");
        Assert.Equal("Perlu persetujuan supervisor", ((AdjustmentLineItem)Find<DataGrid>(view, "LinesGrid").Items[0]).WarningText);

        Click(Find<Button>(view, "SaveButton"));

        Assert.Contains("approve:stock.adjust.approve:spv", _api.Calls);
        Assert.Equal([null, "tok-ps"], _api.AdjustmentRequests.Select(r => r.ApprovalToken));
        Assert.Equal(_api.AdjustmentRequests[0].Id, _api.AdjustmentRequests[1].Id);
        Assert.Contains("tersimpan", Find<TextBlock>(view, "InfoText").Text);
    });

    [Fact]
    public void An_expiry_product_asks_for_the_date_and_search_keys_reach_the_results() => WithForm((view, vm) =>
    {
        Scan(view, "SUSU777", "-2");
        var expiry = Find<TextBox>(view, "ExpiryBox");
        Assert.True(HasFocus(expiry));
        expiry.Text = "31/01/2027";
        PressKey(expiry, Key.Enter);
        DoEvents();
        Assert.Equal("31/01/2027", ((AdjustmentLineItem)Find<DataGrid>(view, "LinesGrid").Items[0]).ExpiryText);

        var search = Find<TextBox>(view, "SearchBox");
        search.Text = "kantong";
        vm.PendingSearch.GetAwaiter().GetResult();
        DoEvents();
        PressKey(search, Key.Down);
        Assert.Equal(0, Find<DataGrid>(view, "ProductGrid").SelectedIndex);
        PressKey(Focused(view), Key.Enter);
        DoEvents();
        Assert.Equal(2, Find<DataGrid>(view, "LinesGrid").Items.Count);
    });

    [Fact]
    public void The_stock_menu_shows_penyesuaian_stok_only_with_stock_adjust() => OnSta(() =>
    {
        MainViewModel Main(params string[] permissions)
        {
            var session = new SessionState();
            session.SetLogin(Samples.LoginWith(permissions));
            return new MainViewModel(session, new FormFactories(StockAdjustment: () =>
                new StockAdjustmentViewModel(_api, _dialogs, null, (_, _) => Task.CompletedTask)));
        }

        var window = ShowOffScreen(new MainWindow { DataContext = Main("stock.view", "stock.adjust") });
        try
        {
            DoEvents();
            var item = Find<MenuItem>(window, "StockAdjustmentMenuItem");
            Assert.Equal(Visibility.Visible, item.Visibility);
            item.Command.Execute(null);
            DoEvents();
            Assert.IsType<StockAdjustmentViewModel>(((MainViewModel)window.DataContext).SelectedTab);
        }
        finally
        {
            window.Close();
        }
        var other = ShowOffScreen(new MainWindow { DataContext = Main("stock.view") });
        try
        {
            DoEvents();
            Assert.Equal(Visibility.Collapsed, Find<MenuItem>(other, "StockAdjustmentMenuItem").Visibility);
        }
        finally
        {
            other.Close();
        }
    });
}
