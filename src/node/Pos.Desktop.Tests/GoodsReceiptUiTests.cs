using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pos.Desktop.Infrastructure;
using Pos.Desktop.Services;
using Pos.Desktop.ViewModels;
using Pos.Desktop.Views;
using static Pos.Desktop.Tests.Wpf;

namespace Pos.Desktop.Tests;

/// <summary>Menu Stok → Terima Barang and Daftar Terima Barang through real controls and keys.</summary>
[Collection(WpfUiCollection.Name)]
public class GoodsReceiptUiTests
{
    private static readonly Guid PoId = Guid.CreateVersion7();
    private static readonly Guid MilkLine = Guid.CreateVersion7();
    private static readonly Guid SugarLine = Guid.CreateVersion7();
    private static readonly ReceiptLocation Display = new(Guid.CreateVersion7(), "DISPLAY", "Display", "DISPLAY");
    private static readonly ReceiptLocation Storage = new(Guid.CreateVersion7(), "STORAGE", "Gudang", "STORAGE");
    private static readonly ReceiptLocation Damaged = new(Guid.CreateVersion7(), "RUSAK", "Barang rusak", "DAMAGED");

    private readonly FakeNodeApi _api = new();
    private readonly FakeDialogs _dialogs = new() { ConfirmAnswer = true };
    private readonly FakePrinter _printer = new();

    public GoodsReceiptUiTests()
    {
        _api.OpenOrders.Add(new OpenPurchaseOrder(PoId, "HQ-PO-202612-000010", "PT Sumber Makmur", new DateOnly(2026, 12, 1), null, 2, 2));
        _api.OpenOrders.Add(new OpenPurchaseOrder(Guid.CreateVersion7(), "HQ-PO-202612-000011", "CV Lain", new DateOnly(2026, 12, 2), null, 1, 1));
        _api.Orders[PoId] = new PurchaseOrderForReceipt(PoId, "HQ-PO-202612-000010", "SENT", Guid.CreateVersion7(), "PT Sumber Makmur",
            new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5), null,
            [
                new PurchaseOrderLineForReceipt(MilkLine, 1, Guid.CreateVersion7(), "SUSU01", "Susu UHT 200ml", Guid.CreateVersion7(), "KRT",
                    10m, 24m, 2m, 8m, TrackExpiry: true, AllowDecimal: false, ["899100100"]),
                new PurchaseOrderLineForReceipt(SugarLine, 2, Guid.CreateVersion7(), "GULA01", "Gula pasir", Guid.CreateVersion7(), "KG",
                    5m, 1m, 0m, 5m, TrackExpiry: false, AllowDecimal: true, ["899200200"]),
            ],
            [Damaged, Display, Storage], Display.Id, Damaged.Id);
    }

    private GoodsReceiptViewModel Form() =>
        new(_api, _dialogs, Receipts.Service(_api, _dialogs, _printer), (_, _) => Task.CompletedTask);

    private void WithForm(Action<GoodsReceiptView, GoodsReceiptViewModel> test) => OnSta(() =>
    {
        var vm = Form();
        var view = new GoodsReceiptView { DataContext = vm };
        var window = Host(view);
        try
        {
            vm.PendingSearch.GetAwaiter().GetResult();
            DoEvents();
            test(view, vm);
        }
        finally
        {
            window.Close();
        }
    });

    private static UIElement Focused(DependencyObject scope) =>
        (UIElement)FocusManager.GetFocusedElement(FocusManager.GetFocusScope(scope))!;

    private static void Type(GoodsReceiptView view, string box, string text)
    {
        var field = Find<TextBox>(view, box);
        Assert.True(HasFocus(field), $"{box} should have focus, not {Focused(view)}");
        field.Text = text;
        PressKey(field, Key.Enter);
    }

    private static void OpenPo(GoodsReceiptView view, GoodsReceiptViewModel vm)
    {
        var search = Find<TextBox>(view, "OrderSearchBox");
        search.Text = "HQ-PO-202612-000010";
        PressKey(search, Key.Enter);
        vm.PendingSearch.GetAwaiter().GetResult();
        DoEvents();
    }

    [Fact]
    public void Keyboard_flow_scan_good_expiry_damaged_then_f6_saves_and_prints() => WithForm((view, vm) =>
    {
        Assert.True(HasFocus(Find<TextBox>(view, "OrderSearchBox")));
        OpenPo(view, vm);
        Assert.Contains("HQ-PO-202612-000010 · PT Sumber Makmur", Find<TextBlock>(view, "OrderText").Text);
        Assert.Equal(2, Find<DataGrid>(view, "OrderLinesGrid").Items.Count);
        Assert.Equal("DISPLAY - Display", ((ReceiptLocation)Find<ComboBox>(view, "LocationBox").SelectedItem).Display);
        Assert.DoesNotContain(Damaged, vm.Locations);                          // damaged goods go there by themselves

        Find<TextBox>(view, "SupplierDocNoBox").Text = "SJ-7781";
        Type(view, "ScanBox", "899100100");                                  // barcode → the milk line
        Assert.Equal("8", Find<TextBox>(view, "GoodQtyBox").Text);           // default = what is still open
        Type(view, "GoodQtyBox", "6");
        Type(view, "ExpiryBox", "31/03/2027");                               // tracks expiry: asked
        Type(view, "DamagedQtyBox", "");
        Assert.True(HasFocus(Find<TextBox>(view, "ScanBox")));

        Type(view, "ScanBox", "SUSU01");                                     // the SKU works too; a second expiry date
        Type(view, "GoodQtyBox", "1");
        Type(view, "ExpiryBox", "30062027");
        Type(view, "DamagedQtyBox", "1");

        Type(view, "ScanBox", "899200200");                                  // no expiry: Qty Baik → Qty Rusak
        Type(view, "GoodQtyBox", "2,5");
        Assert.True(HasFocus(Find<TextBox>(view, "DamagedQtyBox")));
        Find<ComboBox>(view, "LocationBox").SelectedItem = Storage;
        Type(view, "DamagedQtyBox", "");

        Assert.Equal(3, Find<DataGrid>(view, "EntriesGrid").Items.Count);
        Assert.Equal("8", ((ReceiptOrderLine)Find<DataGrid>(view, "OrderLinesGrid").Items[0]).NowText);
        Assert.Null(vm.WarningMessage);

        PressKey(Find<TextBox>(view, "ScanBox"), Key.F6);

        var request = Assert.Single(_api.GoodsReceiptRequests);
        Assert.Equal((PoId, "SJ-7781"), (request.PurchaseOrderId, request.SupplierDocNo));
        Assert.Equal(
            [(MilkLine, 6m, 0m, new DateOnly(2027, 3, 31), Display.Id), (MilkLine, 1m, 1m, new DateOnly(2027, 6, 30), Display.Id),
                (SugarLine, 2.5m, 0m, (DateOnly?)null, Storage.Id)],
            request.Lines.Select(l => (l.PurchaseOrderLineId, l.GoodQty, l.DamagedQty, l.ExpiryDate, l.LocationId)));
        var job = Assert.Single(_printer.Jobs);
        Assert.Contains("Terima Barang TK01-TB-202612-000001", job.Document);
        Assert.Contains("TK01-TB-202612-000001 tersimpan", Find<TextBlock>(view, "InfoText").Text);
        Assert.Empty(vm.Entries);
        Assert.Equal(2, _api.Calls.Count(c => c == $"order:{PoId}"));           // reloaded: fresh received/remaining
    });

    [Fact]
    public void A_scan_outside_the_po_is_refused_and_missing_expiry_stays_in_the_form() => WithForm((view, vm) =>
    {
        OpenPo(view, vm);
        Type(view, "ScanBox", "123456789");
        Assert.Contains("Barang tidak ada di PO ini: 123456789", Find<TextBlock>(view, "StatusText").Text);
        Assert.True(HasFocus(Find<TextBox>(view, "ScanBox")));

        Type(view, "ScanBox", "899100100");
        Type(view, "GoodQtyBox", "2");
        Type(view, "ExpiryBox", "");
        Type(view, "DamagedQtyBox", "");
        Assert.Contains("wajib diisi tanggal expired", Find<TextBlock>(view, "StatusText").Text);
        Assert.True(HasFocus(Find<TextBox>(view, "ExpiryBox")));
        Assert.Empty(vm.Entries);
    });

    [Fact]
    public void More_than_the_po_still_expects_warns_and_asks_before_saving() => WithForm((view, vm) =>
    {
        OpenPo(view, vm);
        Type(view, "ScanBox", "899200200");
        Type(view, "GoodQtyBox", "7");
        Type(view, "DamagedQtyBox", "");
        Assert.Contains("melebihi sisa PO", Find<TextBlock>(view, "WarningText").Text);
        Assert.Equal("Lebih 2 dari sisa PO", ((ReceiptOrderLine)Find<DataGrid>(view, "OrderLinesGrid").Items[1]).WarningText);

        _dialogs.ConfirmAnswer = false;
        Click(Find<Button>(view, "SaveButton"));
        Assert.Empty(_api.GoodsReceiptRequests);
        Assert.Contains(_dialogs.Asked, a => a.Contains("Gula pasir: Lebih 2 dari sisa PO", StringComparison.Ordinal));

        _dialogs.ConfirmAnswer = true;
        Click(Find<Button>(view, "SaveButton"));
        Assert.Single(_api.GoodsReceiptRequests);
    });

    [Fact]
    public void Shift_del_removes_a_row_and_a_failed_save_is_sent_again_with_the_same_id() => WithForm((view, vm) =>
    {
        OpenPo(view, vm);
        Type(view, "ScanBox", "899200200");
        Type(view, "GoodQtyBox", "1");
        Type(view, "DamagedQtyBox", "");
        Type(view, "ScanBox", "899200200");
        Type(view, "GoodQtyBox", "2");
        Type(view, "DamagedQtyBox", "");
        var grid = Find<DataGrid>(view, "EntriesGrid");
        grid.SelectedIndex = 0;
        DoEvents();
        var scan = Find<TextBox>(view, "ScanBox");
        scan.Focus();
        view.InputBindings.OfType<KeyBinding>().Single(b => b.Key == Key.Delete && b.Modifiers == ModifierKeys.Shift).Command.Execute(null);
        DoEvents();
        Assert.Single(grid.Items.Cast<object>());
        Assert.Equal("2", ((ReceiptEntryItem)grid.Items[0]).GoodText);

        _api.NextGoodsReceiptFailure = new NodeApiException("Node Service tidak dapat dihubungi.", "node_unreachable", null);
        PressKey(scan, Key.F6);
        Assert.Contains("Tekan F6 lagi", Find<TextBlock>(view, "StatusText").Text);
        PressKey(Find<TextBox>(view, "ScanBox"), Key.F6);
        Assert.Equal(2, _api.GoodsReceiptRequests.Count);
        Assert.Equal(_api.GoodsReceiptRequests[0].Id, _api.GoodsReceiptRequests[1].Id);
    });

    [Fact]
    public void Search_keys_down_goes_to_the_results_enter_takes_the_row_and_typing_returns_to_the_box() => WithForm((view, vm) =>
    {
        // PO search: Down → first PO, Enter loads it.
        var orderBox = Find<TextBox>(view, "OrderSearchBox");
        var orders = Find<DataGrid>(view, "OrdersGrid");
        PressKey(orderBox, Key.Down);
        Assert.Equal(0, orders.SelectedIndex);
        PressKey(Focused(view), Key.Enter);
        DoEvents();
        Assert.Equal(PoId, vm.Order?.Id);
        Assert.True(HasFocus(Find<TextBox>(view, "ScanBox")));

        // Scan box over the PO lines: Down, Down, Enter takes the highlighted line → Qty Baik.
        var scan = Find<TextBox>(view, "ScanBox");
        var lines = Find<DataGrid>(view, "OrderLinesGrid");
        PressKey(scan, Key.Down);
        PressKey(Focused(view), Key.Down);
        Assert.Equal(1, lines.SelectedIndex);
        PressKey(Focused(view), Key.Enter);
        Assert.Equal(SugarLine, vm.SelectedOrderLine?.Line.Id);
        Assert.True(HasFocus(Find<TextBox>(view, "GoodQtyBox")));

        // Typing in the lines grid becomes the scan text (a barcode scanner keeps working).
        scan.Focus();
        PressKey(scan, Key.Down);
        TypeChar(Focused(view), "8");
        Assert.True(HasFocus(scan));
        Assert.Equal("8", scan.Text);

        // Up on the top row goes back to the box.
        PressKey(scan, Key.Down);
        PressKey(Focused(view), Key.Up);
        Assert.True(HasFocus(scan));
    });

    [Fact]
    public void The_stock_menu_shows_terima_barang_only_with_goods_receive() => OnSta(() =>
    {
        MainViewModel Main(params string[] permissions)
        {
            var session = new SessionState();
            session.SetLogin(Samples.LoginWith(permissions));
            return new MainViewModel(session, new FormFactories(
                GoodsReceipt: Form, GoodsReceiptList: () => new GoodsReceiptListViewModel(_api, null, () => new DateOnly(2026, 12, 3))));
        }

        var window = ShowOffScreen(new MainWindow { DataContext = Main("goods.receive") });
        try
        {
            DoEvents();
            Assert.IsType<GoodsReceiptViewModel>(((MainViewModel)window.DataContext).SelectedTab);     // warehouse staff start here
            var item = Find<MenuItem>(window, "GoodsReceiptListMenuItem");
            Assert.True(Find<MenuItem>(window, "StockMenu").IsVisible);
            item.Command.Execute(null);
            DoEvents();
            Assert.IsType<GoodsReceiptListViewModel>(((MainViewModel)window.DataContext).SelectedTab);
        }
        finally
        {
            window.Close();
        }

        var other = ShowOffScreen(new MainWindow { DataContext = Main("stock.view") });
        try
        {
            DoEvents();
            Assert.Equal(Visibility.Collapsed, Find<MenuItem>(other, "GoodsReceiptMenuItem").Visibility);
        }
        finally
        {
            other.Close();
        }
    });

    [Fact]
    public void Daftar_terima_barang_shows_lines_on_enter_and_f5_reprints() => OnSta(() =>
    {
        var receipt = new GoodsReceiptInfo(Guid.CreateVersion7(), Guid.Empty, "TK01-TB-202612-000003", PoId, "HQ-PO-202612-000010",
            "PT Sumber Makmur", "SJ-1", new DateTime(2026, 12, 3, 2, 0, 0, DateTimeKind.Utc), "Asia/Jakarta", null, Guid.Empty, "Staf Gudang",
            [new GoodsReceiptLine(1, MilkLine, Guid.Empty, "SUSU01", "Susu UHT 200ml", "KRT", 6m, 1m, 144m, 24m, new DateOnly(2027, 3, 31),
                Display.Id, "DISPLAY", "RUSAK")],
            new ReceiptText("TOKO DEV", null, null, null, null, null));
        _api.GoodsReceipts[receipt.Id] = receipt;
        _api.GoodsReceiptList.Add(new GoodsReceiptSummary(receipt.Id, receipt.Number, receipt.ReceivedAt, receipt.PurchaseOrderNumber,
            receipt.SupplierName, "SJ-1", "Staf Gudang", 1, 24m, "Asia/Jakarta"));
        var vm = new GoodsReceiptListViewModel(_api, Receipts.Service(_api, _dialogs, _printer), () => new DateOnly(2026, 12, 3));
        var view = new GoodsReceiptListView { DataContext = vm };
        var window = Host(view);
        try
        {
            vm.Initialization.GetAwaiter().GetResult();
            DoEvents();
            var rows = Find<DataGrid>(view, "RowsGrid");
            Assert.Single(rows.Items.Cast<object>());
            var row = (GoodsReceiptListRow)rows.Items[0];
            Assert.Equal(("03/12/2026 09:00", "Ada rusak"), (row.TimeText, row.DamagedText));
            Assert.Contains("goods-receipts:2026-12-01:2026-12-03:", _api.Calls);

            rows.Focus();
            PressKey(rows, Key.Enter);
            var detail = Assert.Single(Find<DataGrid>(view, "DetailGrid").Items.Cast<GoodsReceiptDetailRow>());
            Assert.Equal(("6", "1", "31/03/2027", "DISPLAY / rusak: RUSAK"), (detail.GoodText, detail.DamagedText, detail.ExpiryText, detail.LocationText));

            PressKey(rows, Key.F5);
            var job = Assert.Single(_printer.Jobs);
            Assert.Contains("TK01-TB-202612-000003", job.Document);
        }
        finally
        {
            window.Close();
        }
    });
}
