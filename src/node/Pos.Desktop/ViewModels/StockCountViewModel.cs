using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pos.Desktop.Services;
using Pos.Shared.Stock;

namespace Pos.Desktop.ViewModels;

/// <summary>A counted line; system stock and difference stay empty while counting blind.</summary>
public sealed record StockCountRow(StockCountLine Line, string TimeZone)
{
    private static readonly CultureInfo Indonesian = CultureInfo.GetCultureInfo("id-ID");

    public string Code => Line.Sku;
    public string Name => Line.Name;
    public string ExpiryText => Line.ExpiryDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";
    public string EnteredText => Line.IsZeroed ? "anggap 0" : Line.EnteredQty is { } q ? $"{Format(q)} {Line.UnitCode}" : "";
    public string CountedText => $"{Format(Line.CountedQty)} {Line.BaseUnitCode}";
    public string SystemText => Line.SystemQty is { } s ? Format(s) : "";
    public string DifferenceText => Line.SystemQty is { } s ? Format(Line.CountedQty - s) : "";
    public string ByText => $"{Line.CountedByName} {BranchTime.ToLocal(Line.CountedAt, TimeZone):HH:mm}";

    private static string Format(decimal v) => v.ToString("#,0.####", Indonesian);
}

/// <summary>
/// "Stok Opname" (menu Stok, stock.count): pick or start a session (lokasi, cakupan PENUH or SEBAGIAN per kategori,
/// keterangan), then count: Cari/scan with the standard search keys and the "x" quantity in any unit (Expired asked for
/// products that track it). A product counted before asks Tambah or Ganti. Counting is blind by default (setting
/// stock.count_blind). Lines are saved at once, so a session can be left (status COUNTING) and continued, also from
/// other PCs. F6 Ajukan: a PENUH count first lists the products with stock nobody counted; each is scanned or set to 0
/// (F4 Anggap 0). F8 Lembar Hitung exports the product list without quantities. F2 new session, Esc closes.
/// </summary>
public sealed partial class StockCountViewModel : FormTab
{
    private static readonly CultureInfo Indonesian = CultureInfo.GetCultureInfo("id-ID");
    private static readonly string[] DateFormats = ["dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "dd/MM/yy", "ddMMyyyy", "ddMMyy"];

    private readonly INodeApi _api;
    private readonly IDialogService _dialogs;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private CancellationTokenSource? _searchCts;
    private ProductItem? _pending;
    private int _focusSequence;

    public StockCountViewModel(INodeApi api, IDialogService dialogs, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _api = api;
        _dialogs = dialogs;
        _delay = delay ?? Task.Delay;
        Initialization = LoadAsync();
        RequestFocus("sessions");
    }

    public override string Title => "Stok Opname";

    public Task Initialization { get; }

    public Task PendingSearch { get; private set; } = Task.CompletedTask;

    public ObservableCollection<StockCountSummary> Sessions { get; } = [];
    public ObservableCollection<StockCountOption> Locations { get; } = [];
    public ObservableCollection<StockCountOption> Categories { get; } = [];
    public ObservableCollection<ProductItem> Products { get; } = [];
    public ObservableCollection<StockCountRow> Lines { get; } = [];
    public ObservableCollection<UncountedProduct> Uncounted { get; } = [];

    [ObservableProperty] private StockCountSummary? _selectedSession;
    [ObservableProperty] private StockCountOption? _newLocation;
    [ObservableProperty] private bool _newPartial;

    /// <summary>"Stok Awal" (go-live): always the whole location (no Sebagian), never blind.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChoosePartial))]
    private bool _newOpening;
    [ObservableProperty] private StockCountOption? _newCategory;
    [ObservableProperty] private string _newNotes = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCount), nameof(CountText), nameof(IsBlind), nameof(CanCount))]
    private StockCountInfo? _current;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _qtyText = "1";
    [ObservableProperty] private string _expiryText = "";
    [ObservableProperty] private ProductItem? _selectedProduct;
    [ObservableProperty] private UncountedProduct? _selectedUncounted;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string? _infoMessage;
    [ObservableProperty] private FocusRequest? _focusRequest;

    public bool HasCount => Current is not null;

    /// <summary>Sebagian is not possible for a Stok Awal session.</summary>
    public bool CanChoosePartial => !NewOpening;

    /// <summary>Scanning only while the session is still being counted.</summary>
    public bool CanCount => Current?.Status == "COUNTING";

    public bool IsBlind => Current?.Blind ?? true;

    public string CountText => Current is { } c
        ? $"{c.Number} · {(c.Kind == StockCountRules.Opening ? "STOK AWAL · " : "")}Lokasi {c.LocationCode} · {(c.Scope == StockCountRules.Full ? "PENUH" : "SEBAGIAN")} · {StockCountStatus.Text(c.Status, c.Decision)}"
          + (c.DecisionNotes is { Length: > 0 } n ? $" · Catatan pusat: {n}" : "")
          + (c.Blind ? " · blind count" : "")
        : "Pilih sesi opname atau buat sesi baru [F2]";

    partial void OnNewOpeningChanged(bool value)
    {
        if (value)
            NewPartial = false;
    }

    partial void OnSearchTextChanged(string value)
    {
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        PendingSearch = SearchAsync(value.Trim(), _searchCts.Token);
    }

    private async Task LoadAsync()
    {
        try
        {
            var options = await _api.GetStockCountOptionsAsync();
            foreach (var l in options.Locations)
                Locations.Add(l);
            foreach (var c in options.Categories)
                Categories.Add(c);
            NewLocation = Locations.FirstOrDefault();
            await RefreshSessionsAsync();
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    private async Task RefreshSessionsAsync()
    {
        Sessions.Clear();
        // Open sessions first, then the submitted ones with HQ's decision and note.
        foreach (var s in (await _api.GetStockCountsAsync(null)).OrderBy(s => s.Status == "COUNTING" ? 0 : 1).ThenByDescending(s => s.StartedAt))
            Sessions.Add(s);
        SelectedSession = Sessions.FirstOrDefault();
    }

    /// <summary>F2: a new session with the chosen location and scope.</summary>
    [RelayCommand]
    private async Task CreateSessionAsync()
    {
        if (NewLocation is null)
        {
            StatusMessage = "Pilih lokasi.";
            return;
        }
        try
        {
            var count = await _api.CreateStockCountAsync(new CreateStockCountRequest(Guid.CreateVersion7(), NewLocation.Id,
                NewPartial ? StockCountRules.Partial : StockCountRules.Full,
                NewPartial && NewCategory is { } cat ? [cat.Id] : null, string.IsNullOrWhiteSpace(NewNotes) ? null : NewNotes.Trim(),
                NewOpening ? StockCountRules.Opening : StockCountRules.Regular));
            NewNotes = "";
            NewOpening = false;
            await RefreshSessionsAsync();
            Show(count);
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    /// <summary>Enter on a session: continue counting it.</summary>
    [RelayCommand]
    private async Task OpenSessionAsync(StockCountSummary? session)
    {
        if ((session ?? SelectedSession) is not { } s)
            return;
        try
        {
            Show(await _api.GetStockCountAsync(s.Id));
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    private void Show(StockCountInfo count)
    {
        Current = count;
        Lines.Clear();
        foreach (var line in count.Lines)
            Lines.Add(new StockCountRow(line, count.TimeZone));
        Uncounted.Clear();
        StatusMessage = null;
        RequestFocus("search");
    }

    // ---- counting -------------------------------------------------------------------------------------

    private async Task SearchAsync(string text, CancellationToken token)
    {
        try
        {
            await _delay(SalesViewModel.SearchDelay, token);
            if (token.IsCancellationRequested)
                return;
            var found = text.Length == 0 ? [] : await _api.SearchProductsAsync(text, token);
            if (token.IsCancellationRequested)
                return;
            Products.Clear();
            foreach (var p in found)
                Products.Add(p);
            SelectedProduct = Products.FirstOrDefault();
        }
        catch (OperationCanceledException)
        {
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    /// <summary>Enter in Cari: exact barcode/code wins, otherwise the first result.</summary>
    [RelayCommand]
    private async Task SearchEnterAsync()
    {
        var text = SearchText.Trim();
        if (text.Length == 0 || Current is null)
            return;
        _searchCts?.Cancel();
        try
        {
            var results = await _api.SearchProductsAsync(text);
            if ((results.FirstOrDefault(r => r.IsExactMatch) ?? results.FirstOrDefault()) is { } chosen)
                await TakeAsync(chosen);
            else
                StatusMessage = $"Barang tidak ditemukan: {text}";
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    /// <summary>Enter on a search result.</summary>
    [RelayCommand]
    private Task AddSelectedProductAsync() => SelectedProduct is { } p ? TakeAsync(p) : Task.CompletedTask;

    private async Task TakeAsync(ProductItem product)
    {
        if (product.TrackExpiry && ExpiryText.Trim().Length == 0)
        {
            _pending = product;
            StatusMessage = $"{product.Name}: isi tanggal expired lalu Enter.";
            RequestFocus("expiry");
            return;
        }
        await CountAsync(product);
    }

    /// <summary>Enter in Expired: counts the product waiting for its date.</summary>
    [RelayCommand]
    private async Task ExpiryEnterAsync()
    {
        if (_pending is { } product)
            await CountAsync(product);
        else
            RequestFocus("search");
    }

    private async Task CountAsync(ProductItem product)
    {
        if (Current is not { } count)
            return;
        if (!decimal.TryParse(QtyText.Trim(), NumberStyles.Number, Indonesian, out var qty) || qty < 0)
        {
            StatusMessage = "Isi jumlah (x) dengan angka, boleh 0.";
            RequestFocus("qty");
            return;
        }
        DateOnly? expiry = null;
        if (product.TrackExpiry)
        {
            if (!DateOnly.TryParseExact(ExpiryText.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                _pending = product;
                StatusMessage = "Tanggal expired tidak valid (dd/mm/yyyy).";
                RequestFocus("expiry");
                return;
            }
            expiry = parsed;
        }

        try
        {
            try
            {
                await _api.CountStockAsync(count.Id, new CountLineRequest(product.ProductUnitId, qty, expiry, CountMode.New));
            }
            catch (NodeApiException ex) when (ex.Code == "already_counted")
            {
                if (_dialogs.AskAddOrReplace(product.Name) is not { } mode)
                {
                    StatusMessage = "Dibatalkan; hitungan lama tetap.";
                    RequestFocus("search");
                    return;
                }
                await _api.CountStockAsync(count.Id, new CountLineRequest(product.ProductUnitId, qty, expiry, mode));
            }
            _pending = null;
            SearchText = "";
            QtyText = "1";
            ExpiryText = "";
            Products.Clear();
            StatusMessage = null;
            InfoMessage = $"{product.Name}: {qty.ToString("#,0.####", Indonesian)} {product.UnitCode} tercatat.";
            Show(await _api.GetStockCountAsync(count.Id));
            if (Uncounted.Count > 0)
                await LoadUncountedAsync();
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
            RequestFocus("search");
        }
    }

    // ---- uncounted, submit, sheet -------------------------------------------------------------------------------

    private async Task LoadUncountedAsync()
    {
        if (Current is not { } count)
            return;
        Uncounted.Clear();
        foreach (var u in await _api.GetUncountedAsync(count.Id))
            Uncounted.Add(u);
        SelectedUncounted = Uncounted.FirstOrDefault();
    }

    /// <summary>F4 "Anggap 0" for the selected uncounted product.</summary>
    [RelayCommand]
    private async Task ZeroSelectedAsync()
    {
        if (Current is not { } count || SelectedUncounted is not { } product)
            return;
        if (!_dialogs.Confirm($"{product.Name} {product.ExpiryText} tidak dihitung dan dianggap 0 (stok sistemnya akan dinolkan setelah disetujui pusat)?"))
            return;
        try
        {
            Show(await _api.ZeroUncountedAsync(count.Id, [product]));
            await LoadUncountedAsync();
            InfoMessage = $"{product.Name} dianggap 0.";
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    /// <summary>F6 "Ajukan": a PENUH count first needs every product with stock counted or set to 0.</summary>
    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (Current is not { } count || count.Status != "COUNTING")
            return;
        try
        {
            await LoadUncountedAsync();
            if (Uncounted.Count > 0)
            {
                StatusMessage = $"{Uncounted.Count} barang/expired punya stok sistem tapi belum dihitung: scan untuk menghitung, atau pilih lalu Anggap 0 [F4].";
                RequestFocus("uncounted");
                return;
            }
            if (!_dialogs.Confirm($"Ajukan {count.Number} ({count.Lines.Count} baris) ke pusat? Setelah diajukan opname terkunci."))
                return;
            var submitted = await _api.SubmitStockCountAsync(count.Id);
            Show(submitted);
            InfoMessage = $"{submitted.Number} diajukan ke pusat.";
            await RefreshSessionsAsync();
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    /// <summary>F8 "Lembar Hitung": products of the location (in scope) without stock figures, for counting on paper.</summary>
    [RelayCommand]
    private async Task ExportSheetAsync()
    {
        if (Current is not { } count)
            return;
        var path = _dialogs.AskSaveFile($"Lembar Hitung {count.Number}.xlsx");
        if (path is null)
            return;
        try
        {
            var rows = await _api.GetCountSheetAsync(count.Id);
            XlsxWriter.Write(path, "Lembar Hitung", ["Kode Barang", "Nama Barang", "Kategori", "Satuan", "Expired", "Qty Hitung"],
                rows.Select(r => (IReadOnlyList<object?>)[r.Sku, r.Name, r.Category, r.BaseUnitCode, r.TrackExpiry ? "____/____/______" : "", null]));
            InfoMessage = $"Lembar hitung ({rows.Count} barang) disimpan ke {path}.";
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"File tidak dapat disimpan: {ex.Message}";
        }
    }

    /// <summary>Esc: closes (counted lines are already saved; the session stays COUNTING).</summary>
    [RelayCommand]
    private void Close() => RaiseCloseRequested();

    private void RequestFocus(string target) => FocusRequest = new FocusRequest(target, ++_focusSequence);
}
