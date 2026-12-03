using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pos.Desktop.Services;
using Pos.Shared.Auth;

namespace Pos.Desktop.ViewModels;

/// <summary>One entered line: signed quantity in the product's unit, expiry for products that track it.</summary>
public sealed record AdjustmentLineItem(ProductItem Item, decimal Qty, DateOnly? ExpiryDate, bool OverLimit)
{
    private static readonly CultureInfo Indonesian = CultureInfo.GetCultureInfo("id-ID");

    public string Code => Item.Sku;
    public string Name => Item.Name;
    public string UnitCode => Item.UnitCode;
    public string QtyText => (Qty > 0 ? "+" : "") + Qty.ToString("#,0.####", Indonesian);
    public string ExpiryText => ExpiryDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";
    public string WarningText => OverLimit ? "Perlu persetujuan supervisor" : "";
}

/// <summary>
/// "Penyesuaian Stok" (menu Stok, stock.adjust): barang hilang, rusak, dibuang, kedaluwarsa dimusnahkan. Lokasi, Alasan
/// (ADJUSTMENT reasons from HQ), Keterangan (required), then Cari/scan with the standard search keys and a signed "x"
/// quantity (-3 = kurang, 2 = tambah); products that track expiry ask Expired first. Lines above setting
/// stock.adjust_approval_qty are marked; F6 Simpan asks a supervisor's password when the Node Service requires it,
/// then prints the Bukti Penyesuaian Stok. Shift+Del removes a line, Esc closes.
/// </summary>
public sealed partial class StockAdjustmentViewModel : FormTab
{
    private static readonly CultureInfo Indonesian = CultureInfo.GetCultureInfo("id-ID");
    private static readonly string[] DateFormats = ["dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "dd/MM/yy", "ddMMyyyy", "ddMMyy"];

    private readonly INodeApi _api;
    private readonly IDialogService _dialogs;
    private readonly ReceiptService? _receipts;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private CancellationTokenSource? _searchCts;
    private ProductItem? _pending;
    private Guid? _pendingId;
    private decimal _limit;
    private int _focusSequence;

    public StockAdjustmentViewModel(INodeApi api, IDialogService dialogs, ReceiptService? receipts = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _api = api;
        _dialogs = dialogs;
        _receipts = receipts;
        _delay = delay ?? Task.Delay;
        Initialization = LoadAsync();
        RequestFocus("search");
    }

    public override string Title => "Penyesuaian Stok";

    public Task Initialization { get; }

    public Task PendingSearch { get; private set; } = Task.CompletedTask;

    public ObservableCollection<AdjustmentOption> Locations { get; } = [];
    public ObservableCollection<AdjustmentOption> Reasons { get; } = [];
    public ObservableCollection<ProductItem> Products { get; } = [];
    public ObservableCollection<AdjustmentLineItem> Lines { get; } = [];

    [ObservableProperty] private AdjustmentOption? _location;
    [ObservableProperty] private AdjustmentOption? _reason;
    [ObservableProperty] private string _notesText = "";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _qtyText = "-1";
    [ObservableProperty] private string _expiryText = "";
    [ObservableProperty] private ProductItem? _selectedProduct;
    [ObservableProperty] private AdjustmentLineItem? _selectedLine;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string? _infoMessage;
    [ObservableProperty] private string? _limitText;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private FocusRequest? _focusRequest;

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
            var options = await _api.GetStockAdjustmentOptionsAsync();
            foreach (var l in options.Locations)
                Locations.Add(l);
            foreach (var r in options.Reasons)
                Reasons.Add(r);
            Location = Locations.FirstOrDefault();
            _limit = options.ApprovalLimit;
            LimitText = _limit > 0 ? $"Lebih dari {_limit.ToString("#,0.####", Indonesian)} (satuan dasar) per barang perlu password supervisor." : null;
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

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

    [RelayCommand]
    private async Task SearchEnterAsync()
    {
        var text = SearchText.Trim();
        if (text.Length == 0)
            return;
        _searchCts?.Cancel();
        try
        {
            var results = await _api.SearchProductsAsync(text);
            if ((results.FirstOrDefault(r => r.IsExactMatch) ?? results.FirstOrDefault()) is { } chosen)
                Take(chosen);
            else
                StatusMessage = $"Barang tidak ditemukan: {text}";
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void AddSelectedProduct()
    {
        if (SelectedProduct is { } p)
            Take(p);
    }

    private void Take(ProductItem product)
    {
        if (product.TrackExpiry && ExpiryText.Trim().Length == 0)
        {
            _pending = product;
            StatusMessage = $"{product.Name}: isi tanggal expired lalu Enter.";
            RequestFocus("expiry");
            return;
        }
        Add(product);
    }

    [RelayCommand]
    private void ExpiryEnter()
    {
        if (_pending is { } product)
            Add(product);
        else
            RequestFocus("search");
    }

    private void Add(ProductItem product)
    {
        if (!decimal.TryParse(QtyText.Trim(), NumberStyles.Number, Indonesian, out var qty) || qty == 0)
        {
            StatusMessage = "Isi jumlah (x): minus = kurang, plus = tambah, tidak boleh 0.";
            RequestFocus("qty");
            return;
        }
        if (!product.AllowDecimal && decimal.Truncate(qty) != qty)
        {
            StatusMessage = $"Jumlah {product.UnitCode} harus bilangan bulat.";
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
        Lines.Add(new AdjustmentLineItem(product, qty, expiry, _limit > 0 && Math.Abs(qty * product.Conversion) > _limit));
        SelectedLine = Lines[^1];
        _pending = null;
        _pendingId = null;
        SearchText = "";
        QtyText = "-1";
        ExpiryText = "";
        Products.Clear();
        StatusMessage = null;
        InfoMessage = null;
        RequestFocus("search");
    }

    /// <summary>Shift+Del: removes the selected line.</summary>
    [RelayCommand]
    private void DeleteLine()
    {
        if (SelectedLine is not { } line)
            return;
        Lines.Remove(line);
        _pendingId = null;
        SelectedLine = Lines.LastOrDefault();
        RequestFocus("search");
    }

    /// <summary>F6 / Simpan: keterangan required; a supervisor's password when the limit is exceeded.</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy)
            return;
        if (Location is null || Reason is null)
        {
            StatusMessage = "Pilih lokasi dan alasan.";
            return;
        }
        if (string.IsNullOrWhiteSpace(NotesText))
        {
            StatusMessage = "Keterangan wajib diisi.";
            RequestFocus("notes");
            return;
        }
        if (Lines.Count == 0)
        {
            StatusMessage = "Belum ada barang.";
            RequestFocus("search");
            return;
        }
        _pendingId ??= Guid.CreateVersion7();
        var request = new CreateStockAdjustmentRequest(_pendingId.Value, Location.Id, Reason.Id, NotesText.Trim(),
            Lines.Select(l => new AdjustmentLineRequest(l.Item.ProductUnitId, l.Qty, l.ExpiryDate)).ToList());
        IsBusy = true;
        try
        {
            StockAdjustmentInfo saved;
            try
            {
                saved = await _api.CreateStockAdjustmentAsync(request);
            }
            catch (NodeApiException ex) when (ex.Code == "adjust_approval_required")
            {
                if (_dialogs.AskSupervisor("Penyesuaian stok di atas batas") is not { } supervisor)
                {
                    StatusMessage = "Penyesuaian belum disimpan: perlu password supervisor.";
                    return;
                }
                var approval = await _api.ApproveAsync(Permissions.StockAdjustApprove, supervisor.Username, supervisor.Password);
                saved = await _api.CreateStockAdjustmentAsync(request with { ApprovalToken = approval.ApprovalToken });
            }
            _receipts?.PrintStockAdjustment(saved);
            Lines.Clear();
            NotesText = "";
            _pendingId = null;
            StatusMessage = null;
            InfoMessage = $"Penyesuaian {saved.Number} tersimpan ({saved.Lines.Count} barang).";
        }
        catch (NodeApiException ex) when (ex.Code is "node_unreachable")
        {
            StatusMessage = $"{ex.Message} Tekan F6 lagi untuk mengirim ulang penyesuaian yang sama (tidak akan tercatat dua kali).";
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
        RequestFocus("search");
    }

    [RelayCommand]
    private void Close()
    {
        if (Lines.Count > 0 && !_dialogs.Confirm("Penyesuaian belum disimpan. Tutup dan buang daftar barang ini?"))
            return;
        RaiseCloseRequested();
    }

    public override void RequestClose() => CloseCommand.Execute(null);

    private void RequestFocus(string target) => FocusRequest = new FocusRequest(target, ++_focusSequence);
}
