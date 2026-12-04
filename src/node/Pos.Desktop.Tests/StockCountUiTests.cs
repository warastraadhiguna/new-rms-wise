using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pos.Desktop.Services;
using Pos.Desktop.ViewModels;
using Pos.Desktop.Views;
using Pos.Shared.Stock;
using static Pos.Desktop.Tests.Wpf;

namespace Pos.Desktop.Tests;

/// <summary>Menu Stok → Stok Opname through real controls and keys (Tugas 16a).</summary>
[Collection(WpfUiCollection.Name)]
public class StockCountUiTests
{
    private static readonly StockCountOption Rak = new(Guid.CreateVersion7(), "STORAGE", "Gudang");
    private static readonly StockCountOption Snack = new(Guid.CreateVersion7(), "", "Snack");
    private static readonly ProductItem KopiPak = Samples.Product(Guid.CreateVersion7(), "KOPI1", "Kopi sachet", 12000m, unit: "PAK", conversion: 10m, barcode: "PAK777");
    private static readonly ProductItem Susu = Samples.Product(Guid.CreateVersion7(), "SUSU01", "Susu UHT", 6000m) with { TrackExpiry = true };

    private readonly FakeNodeApi _api = new();
    private readonly FakeDialogs _dialogs = new() { ConfirmAnswer = true };

    public StockCountUiTests()
    {
        _api.Catalog.AddRange([Samples.Amplop, Samples.AmplopPak, Samples.Kantong, Susu, KopiPak]);
        _api.CountOptions = new StockCountOptions([Rak], [Snack], Blind: true);
    }

    private void WithForm(Action<StockCountView, StockCountViewModel> test) => OnSta(() =>
    {
        var vm = new StockCountViewModel(_api, _dialogs, (_, _) => Task.CompletedTask);
        var view = new StockCountView { DataContext = vm };
        var window = Host(view);
        try
        {
            vm.Initialization.GetAwaiter().GetResult();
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

    private static void NewSession(StockCountView view)
    {
        Click(Find<Button>(view, "NewSessionButton"));
        DoEvents();
    }

    private static void Scan(StockCountView view, string code, string qty = "1")
    {
        Find<TextBox>(view, "QtyBox").Text = qty;
        var search = Find<TextBox>(view, "SearchBox");
        search.Text = code;
        PressKey(search, Key.Enter);
        DoEvents();
    }

    [Fact]
    public void A_new_full_session_counts_scans_blind_and_a_second_scan_asks_tambah_or_ganti() => WithForm((view, vm) =>
    {
        NewSession(view);
        Assert.Contains("create-count:FULL:", _api.Calls);
        Assert.Contains("PENUH", Find<TextBlock>(view, "CountText").Text);
        Assert.True(HasFocus(Find<TextBox>(view, "SearchBox")));

        Scan(view, Samples.Kantong.Barcode!, "3");
        var request = Assert.Single(_api.CountRequests);
        Assert.Equal((Samples.Kantong.ProductUnitId, 3m, CountMode.New), (request.ProductUnitId, request.Qty, request.Mode));
        var row = (StockCountRow)Assert.Single(Find<DataGrid>(view, "LinesGrid").Items.Cast<object>());
        Assert.Equal(("3 BUNGKUS", ""), (row.EnteredText, row.SystemText));                  // blind: no system stock
        Assert.Equal("1", Find<TextBox>(view, "QtyBox").Text);

        _dialogs.AddOrReplaceAnswer = CountMode.Add;
        Scan(view, "5113", "2");
        Assert.Contains("add-or-replace:2_HD kantong hitam 3kg", _dialogs.Asked);
        Assert.Equal(CountMode.Add, _api.CountRequests[^1].Mode);
        Assert.StartsWith("5 ", ((StockCountRow)Find<DataGrid>(view, "LinesGrid").Items[0]).CountedText);      // 3 + 2 in base units

        // Another unit of a product: counted in base units (1 PAK = 10 PCS).
        Scan(view, "PAK777", "2");
        Assert.Equal(KopiPak.ProductUnitId, _api.CountRequests[^1].ProductUnitId);
    });

    [Fact]
    public void An_expiry_product_asks_for_the_date_first() => WithForm((view, vm) =>
    {
        NewSession(view);
        Scan(view, Susu.Barcode!, "4");
        Assert.Empty(_api.CountRequests);
        var expiry = Find<TextBox>(view, "ExpiryBox");
        Assert.True(HasFocus(expiry));
        expiry.Text = "31/03/2027";
        PressKey(expiry, Key.Enter);
        DoEvents();

        var request = Assert.Single(_api.CountRequests);
        Assert.Equal((4m, new DateOnly(2027, 3, 31)), (request.Qty, request.ExpiryDate));
        Assert.Equal("31/03/2027", ((StockCountRow)Find<DataGrid>(view, "LinesGrid").Items[0]).ExpiryText);
        Assert.Equal("", expiry.Text);
    });

    [Fact]
    public void Search_keys_down_to_the_results_and_enter_counts_the_highlighted_product() => WithForm((view, vm) =>
    {
        NewSession(view);
        var search = Find<TextBox>(view, "SearchBox");
        search.Text = "amplop";
        vm.PendingSearch.GetAwaiter().GetResult();
        DoEvents();
        PressKey(search, Key.Down);
        PressKey(Focused(view), Key.Down);
        Assert.Equal(1, Find<DataGrid>(view, "ProductGrid").SelectedIndex);
        PressKey(Focused(view), Key.Enter);
        DoEvents();
        Assert.Equal(Samples.AmplopPak.ProductUnitId, Assert.Single(_api.CountRequests).ProductUnitId);
    });

    [Fact]
    public void Ajukan_lists_what_was_not_counted_f4_sets_it_to_zero_then_f6_submits() => WithForm((view, vm) =>
    {
        NewSession(view);
        Scan(view, "5113", "1");
        var forgotten = new UncountedProduct(Samples.AmplopId, "13589", "2023_amplop lebaran karakter", null, "PCS", null);
        _api.Uncounted.Add(forgotten);

        PressKey(Find<TextBox>(view, "SearchBox"), Key.F6);
        Assert.DoesNotContain(_api.Calls, c => c.StartsWith("submit-count", StringComparison.Ordinal));
        Assert.Contains("1 barang/expired punya stok sistem tapi belum dihitung", Find<TextBlock>(view, "StatusText").Text);
        var uncounted = Find<DataGrid>(view, "UncountedGrid");
        Assert.Single(uncounted.Items.Cast<object>());
        Assert.True(Focused(view) is DependencyObject d && (ReferenceEquals(d, uncounted) || uncounted.IsAncestorOf(d)));

        PressKey(Focused(view), Key.F4);
        Assert.Contains($"zero:{Samples.AmplopId}", _api.Calls);
        Assert.Empty(uncounted.Items.Cast<object>());
        Assert.Equal("anggap 0", ((StockCountRow)Find<DataGrid>(view, "LinesGrid").Items[1]).EnteredText);

        PressKey(Find<TextBox>(view, "SearchBox"), Key.F6);
        Assert.Contains(_api.Calls, c => c.StartsWith("submit-count", StringComparison.Ordinal));
        Assert.Contains("Menunggu pusat", Find<TextBlock>(view, "CountText").Text);
        Assert.Contains("diajukan ke pusat", Find<TextBlock>(view, "InfoText").Text);
    });

    [Fact]
    public void Stok_awal_is_a_full_session_that_is_not_blind_and_shows_its_kind() => WithForm((view, vm) =>
    {
        var partial = Find<CheckBox>(view, "PartialBox");
        partial.IsChecked = true;
        Toggle(Find<CheckBox>(view, "OpeningBox"));
        DoEvents();
        Assert.Equal((false, false), (partial.IsChecked, partial.IsEnabled));       // Stok Awal is always the whole location

        NewSession(view);
        Assert.Contains("create-count:FULL::OPENING", _api.Calls);
        var header = Find<TextBlock>(view, "CountText").Text;
        Assert.Contains("STOK AWAL", header);
        Assert.DoesNotContain("blind", header);
        Assert.False(Find<CheckBox>(view, "OpeningBox").IsChecked);                 // the next session is ordinary again
        Assert.True(partial.IsEnabled);
        var session = (StockCountSummary)Assert.Single(Find<DataGrid>(view, "SessionsGrid").Items.Cast<object>());
        Assert.Equal("Stok Awal", session.KindText);
    });

    [Fact]
    public void A_partial_session_by_category_and_continuing_an_open_session() => WithForm((view, vm) =>
    {
        Find<CheckBox>(view, "PartialBox").IsChecked = true;
        Find<ComboBox>(view, "CategoryBox").SelectedItem = Snack;
        NewSession(view);
        Assert.Contains($"create-count:PARTIAL:{Snack.Id}", _api.Calls);
        Assert.Contains("SEBAGIAN", Find<TextBlock>(view, "CountText").Text);

        // Another PC: the open session is in the list; Enter continues it.
        var sessions = Find<DataGrid>(view, "SessionsGrid");
        Assert.Single(sessions.Items.Cast<object>());
        sessions.SelectedIndex = 0;
        sessions.Focus();
        PressKey(sessions, Key.Enter);
        Assert.Contains(_api.Calls, c => c.StartsWith("count:", StringComparison.Ordinal));
    });

    [Fact]
    public void Submitted_sessions_show_hq_s_decision_and_note_and_cannot_be_counted() => OnSta(() =>
    {
        var id = Guid.CreateVersion7();
        _api.StockCounts[id] = new StockCountInfo(id, "TK01-SO-202612-000009", Rak.Id, Rak.Code, "FULL", [], "SUBMITTED", DateTime.UtcNow.AddDays(-1),
            DateTime.UtcNow, null, "Staf Gudang", "Asia/Jakarta", false, [], "REJECTED", "Hitung ulang rak B");
        var vm = new StockCountViewModel(_api, _dialogs, (_, _) => Task.CompletedTask);
        var view = new StockCountView { DataContext = vm };
        var window = Host(view);
        try
        {
            vm.Initialization.GetAwaiter().GetResult();
            DoEvents();
            var sessions = Find<DataGrid>(view, "SessionsGrid");
            var row = (StockCountSummary)Assert.Single(sessions.Items.Cast<object>());
            Assert.Equal(("Ditolak", "Hitung ulang rak B"), (row.StatusText, row.DecisionNotes));

            sessions.SelectedIndex = 0;
            sessions.Focus();
            PressKey(sessions, Key.Enter);
            Assert.Contains("Ditolak · Catatan pusat: Hitung ulang rak B", Find<TextBlock>(view, "CountText").Text);
            Assert.False(Find<TextBox>(view, "SearchBox").IsEnabled);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void F8_exports_the_count_sheet_without_stock_figures() => WithForm((view, vm) =>
    {
        NewSession(view);
        _api.CountSheet.Add(new CountSheetRow("5113", "2_HD kantong hitam 3kg", "Plastik", "BUNGKUS", false));
        _dialogs.SaveFilePath = Path.Combine(Path.GetTempPath(), $"lembar-{Guid.NewGuid():N}.xlsx");
        try
        {
            PressKey(Find<TextBox>(view, "SearchBox"), Key.F8);
            Assert.True(File.Exists(_dialogs.SaveFilePath));
            Assert.Contains("Lembar hitung (1 barang)", Find<TextBlock>(view, "InfoText").Text);
        }
        finally
        {
            File.Delete(_dialogs.SaveFilePath);
        }
    });

    [Fact]
    public void The_stock_menu_shows_stok_opname_only_with_stock_count() => OnSta(() =>
    {
        MainViewModel Main(params string[] permissions)
        {
            var session = new SessionState();
            session.SetLogin(Samples.LoginWith(permissions));
            return new MainViewModel(session, new FormFactories(StockCount: () => new StockCountViewModel(_api, _dialogs, (_, _) => Task.CompletedTask)));
        }

        var window = ShowOffScreen(new MainWindow { DataContext = Main("stock.count") });
        try
        {
            DoEvents();
            Assert.IsType<StockCountViewModel>(((MainViewModel)window.DataContext).SelectedTab);
            Assert.True(Find<MenuItem>(window, "StockCountMenuItem").IsVisible || Find<MenuItem>(window, "StockMenu").IsVisible);
        }
        finally
        {
            window.Close();
        }
        var other = ShowOffScreen(new MainWindow { DataContext = Main("stock.view") });
        try
        {
            DoEvents();
            Assert.Equal(Visibility.Collapsed, Find<MenuItem>(other, "StockCountMenuItem").Visibility);
        }
        finally
        {
            other.Close();
        }
    });
}
