using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pos.Desktop.Services;

namespace Pos.Desktop.ViewModels;

/// <summary>A PO line in Terima Barang: ordered, received earlier, remaining and what this receipt adds (PO unit).</summary>
public sealed partial class ReceiptOrderLine(PurchaseOrderLineForReceipt line) : ObservableObject
{
    private static readonly CultureInfo Indonesian = CultureInfo.GetCultureInfo("id-ID");

    public PurchaseOrderLineForReceipt Line { get; } = line;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NowText), nameof(IsOver), nameof(WarningText))]
    private decimal _receivingNow;

    public int No => Line.LineNo;
    public string Code => Line.Sku;
    public string Name => Line.Name;
    public string UnitCode => Line.UnitCode;
    public string OrderedText => Format(Line.Qty);
    public string ReceivedText => Format(Line.ReceivedQty);
    public string RemainingText => Format(Line.RemainingQty);
    public string NowText => ReceivingNow == 0 ? "" : Format(ReceivingNow);

    /// <summary>More than the PO still expects (allowed, shown as a warning).</summary>
    public bool IsOver => ReceivingNow > Line.RemainingQty;

    public string WarningText => IsOver ? $"Lebih {Format(ReceivingNow - Line.RemainingQty)} dari sisa PO" : "";

    /// <summary>A scan of the product's barcode (any unit) or its SKU selects this line.</summary>
    public bool Matches(string code) =>
        string.Equals(Line.Sku, code, StringComparison.OrdinalIgnoreCase) || Line.Barcodes.Contains(code, StringComparer.Ordinal);

    public static string Format(decimal value) => value.ToString("#,0.####", Indonesian);
}

/// <summary>One entered row: good and damaged quantity (PO unit), expiry, destination location.</summary>
public sealed record ReceiptEntryItem(ReceiptOrderLine Order, decimal GoodQty, decimal DamagedQty, DateOnly? ExpiryDate, ReceiptLocation Location)
{
    public string Code => Order.Code;
    public string Name => Order.Name;
    public string UnitCode => Order.UnitCode;
    public string GoodText => ReceiptOrderLine.Format(GoodQty);
    public string DamagedText => DamagedQty == 0 ? "" : ReceiptOrderLine.Format(DamagedQty);
    public string ExpiryText => ExpiryDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";
    public string LocationCode => Location.Code;
}

/// <summary>
/// "Terima Barang" (menu Stok, goods.receive): pick an open PO of this node (search by PO number or supplier, standard
/// search keys), then per PO line enter the good quantity, expiry date (one row per date), damaged quantity (to the
/// DAMAGED location) and the destination location (default STORAGE at a warehouse, DISPLAY at a store). A scan or SKU
/// in "Scan" selects the matching PO line; a product outside the PO is refused. Receiving more than the PO still
/// expects is a warning, not a block. F6 saves with a client id (a retry is stored once) and prints the "Bukti Terima
/// Barang". Shift+Del removes an entered row, F3 picks another PO, Esc closes.
/// </summary>
public sealed partial class GoodsReceiptViewModel : FormTab
{
    private static readonly CultureInfo Indonesian = CultureInfo.GetCultureInfo("id-ID");
    private static readonly string[] DateFormats = ["dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy", "dd/MM/yy", "ddMMyyyy", "ddMMyy"];

    private readonly INodeApi _api;
    private readonly IDialogService _dialogs;
    private readonly ReceiptService? _receipts;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private CancellationTokenSource? _searchCts;
    private Guid? _pendingId;
    private int _focusSequence;

    public GoodsReceiptViewModel(INodeApi api, IDialogService dialogs, ReceiptService? receipts = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _api = api;
        _dialogs = dialogs;
        _receipts = receipts;
        _delay = delay ?? Task.Delay;
        PendingSearch = SearchOrdersAsync("", CancellationToken.None);
        RequestFocus("order");
    }

    public override string Title => "Terima Barang";

    /// <summary>The running (debounced) PO search.</summary>
    public Task PendingSearch { get; private set; }

    public ObservableCollection<OpenPurchaseOrder> OpenOrders { get; } = [];
    public ObservableCollection<ReceiptOrderLine> OrderLines { get; } = [];
    public ObservableCollection<ReceiptLocation> Locations { get; } = [];
    public ObservableCollection<ReceiptEntryItem> Entries { get; } = [];

    public Guid? PendingId => _pendingId;

    [ObservableProperty] private string _orderSearchText = "";
    [ObservableProperty] private OpenPurchaseOrder? _selectedOpenOrder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOrder), nameof(OrderText))]
    private PurchaseOrderForReceipt? _order;

    [ObservableProperty] private ReceiptOrderLine? _selectedOrderLine;
    [ObservableProperty] private ReceiptEntryItem? _selectedEntry;
    [ObservableProperty] private string _scanText = "";
    [ObservableProperty] private string _goodQtyText = "";
    [ObservableProperty] private string _expiryText = "";
    [ObservableProperty] private string _damagedQtyText = "";
    [ObservableProperty] private ReceiptLocation? _entryLocation;
    [ObservableProperty] private string _supplierDocNo = "";
    [ObservableProperty] private string _notesText = "";
    [ObservableProperty] private string? _warningMessage;
    [ObservableProperty] private string? _infoMessage;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private FocusRequest? _focusRequest;

    public bool HasOrder => Order is not null;

    public string OrderText => Order is { } o
        ? $"{o.Number} · {o.SupplierName} · Tgl PO {o.OrderDate:dd/MM/yyyy}" + (o.ExpectedDate is { } e ? $" · Perkiraan tiba {e:dd/MM/yyyy}" : "")
        : "Belum ada PO dipilih";

    partial void OnOrderSearchTextChanged(string value)
    {
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        PendingSearch = SearchOrdersAsync(value.Trim(), _searchCts.Token);
    }

    private async Task SearchOrdersAsync(string text, CancellationToken token)
    {
        try
        {
            if (text.Length > 0)
                await _delay(SalesViewModel.SearchDelay, token);
            if (token.IsCancellationRequested)
                return;
            var found = await _api.GetOpenPurchaseOrdersAsync(text, token);
            if (token.IsCancellationRequested)
                return;
            OpenOrders.Clear();
            foreach (var order in found)
                OpenOrders.Add(order);
            SelectedOpenOrder = OpenOrders.FirstOrDefault();
        }
        catch (OperationCanceledException)
        {
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    /// <summary>Enter in the PO search box: an exact PO number wins, else the only / first result.</summary>
    [RelayCommand]
    private async Task OrderSearchEnterAsync()
    {
        _searchCts?.Cancel();
        await SearchOrdersAsync(OrderSearchText.Trim(), CancellationToken.None);
        var chosen = OpenOrders.FirstOrDefault(o => string.Equals(o.Number, OrderSearchText.Trim(), StringComparison.OrdinalIgnoreCase))
                     ?? OpenOrders.FirstOrDefault();
        if (chosen is null)
        {
            StatusMessage = $"PO terbuka tidak ditemukan: {OrderSearchText.Trim()}";
            return;
        }
        await LoadOrderAsync(chosen);
    }

    /// <summary>Enter / double-click on a PO in the results.</summary>
    [RelayCommand]
    private Task TakeOrderAsync(OpenPurchaseOrder? order) => (order ?? SelectedOpenOrder) is { } o ? LoadOrderAsync(o) : Task.CompletedTask;

    private async Task LoadOrderAsync(OpenPurchaseOrder order)
    {
        if (Entries.Count > 0 && Order?.Id != order.Id && !_dialogs.Confirm("Penerimaan belum disimpan. Ganti PO dan buang isian ini?"))
            return;
        await ReloadOrderAsync(order.Id, keepEntries: Order?.Id == order.Id);
    }

    private async Task ReloadOrderAsync(Guid orderId, bool keepEntries)
    {
        try
        {
            var order = await _api.GetPurchaseOrderForReceiptAsync(orderId);
            if (!keepEntries)
            {
                Entries.Clear();
                SupplierDocNo = "";
                NotesText = "";
                _pendingId = null;
            }
            Order = order;
            OrderLines.Clear();
            foreach (var line in order.Lines)
                OrderLines.Add(new ReceiptOrderLine(line));
            Locations.Clear();
            foreach (var location in order.Locations.Where(l => l.Type != "DAMAGED"))
                Locations.Add(location);
            EntryLocation = Locations.FirstOrDefault(l => l.Id == order.DefaultLocationId) ?? Locations.FirstOrDefault();
            SelectedOrderLine = OrderLines.FirstOrDefault();
            OrderSearchText = "";
            StatusMessage = null;
            Recount();
            RequestFocus("scan");
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    /// <summary>F3: back to the PO search.</summary>
    [RelayCommand]
    private void ChangeOrder() => RequestFocus("order");

    // ---- entering rows ----------------------------------------------------------------------------

    /// <summary>Enter in Scan: the PO line whose product has this barcode or SKU; anything else is not in the PO.</summary>
    [RelayCommand]
    private void ScanEnter()
    {
        var code = ScanText.Trim();
        if (Order is null)
        {
            StatusMessage = "Pilih PO dulu.";
            RequestFocus("order");
            return;
        }
        if (code.Length == 0)
        {
            if (SelectedOrderLine is not null)
                BeginEntry(SelectedOrderLine);
            return;
        }
        var line = OrderLines.FirstOrDefault(l => l.Matches(code));
        if (line is null)
        {
            StatusMessage = $"Barang tidak ada di PO ini: {code}";
            ScanText = "";
            RequestFocus("scan");
            return;
        }
        BeginEntry(line);
    }

    /// <summary>Enter on a PO line (SearchNavigation takes the highlighted row).</summary>
    [RelayCommand]
    private void TakeOrderLine(ReceiptOrderLine? line)
    {
        if ((line ?? SelectedOrderLine) is { } l)
            BeginEntry(l);
    }

    private void BeginEntry(ReceiptOrderLine line)
    {
        SelectedOrderLine = line;
        ScanText = "";
        GoodQtyText = ReceiptOrderLine.Format(Math.Max(0m, line.Line.RemainingQty - line.ReceivingNow));
        ExpiryText = "";
        DamagedQtyText = "";
        StatusMessage = null;
        RequestFocus("good");
    }

    /// <summary>Enter in Qty Baik: Expired when the product tracks expiry, else Qty Rusak.</summary>
    [RelayCommand]
    private void GoodEnter() => RequestFocus(SelectedOrderLine?.Line.TrackExpiry == true ? "expiry" : "damaged");

    [RelayCommand]
    private void ExpiryEnter() => RequestFocus("damaged");

    /// <summary>Enter in Qty Rusak (or Tambah): adds the row and goes back to Scan.</summary>
    [RelayCommand]
    private void AddEntry()
    {
        if (SelectedOrderLine is not { } line)
        {
            StatusMessage = "Pilih barang dari PO (scan atau pilih baris).";
            RequestFocus("scan");
            return;
        }
        if (!TryQty(GoodQtyText, out var good) || !TryQty(DamagedQtyText, out var damaged) || good + damaged <= 0)
        {
            StatusMessage = "Isi Qty Baik dan/atau Qty Rusak (angka, tidak minus, tidak keduanya 0).";
            RequestFocus("good");
            return;
        }
        if (!line.Line.AllowDecimal && (good != decimal.Truncate(good) || damaged != decimal.Truncate(damaged)))
        {
            StatusMessage = $"Jumlah {line.UnitCode} harus bilangan bulat.";
            RequestFocus("good");
            return;
        }
        DateOnly? expiry = null;
        if (line.Line.TrackExpiry)
        {
            if (!DateOnly.TryParseExact(ExpiryText.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                StatusMessage = "Barang ini wajib diisi tanggal expired (dd/mm/yyyy).";
                RequestFocus("expiry");
                return;
            }
            expiry = parsed;
        }
        if (EntryLocation is null)
        {
            StatusMessage = "Pilih lokasi tujuan.";
            return;
        }

        InfoMessage = null;
        Entries.Add(new ReceiptEntryItem(line, good, damaged, expiry, EntryLocation));
        SelectedEntry = Entries[^1];
        GoodQtyText = "";
        ExpiryText = "";
        DamagedQtyText = "";
        StatusMessage = null;
        DocumentChanged();
        RequestFocus("scan");
    }

    private static bool TryQty(string text, out decimal qty)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            qty = 0;
            return true;
        }
        return decimal.TryParse(text.Trim(), NumberStyles.Number, Indonesian, out qty) && qty >= 0;
    }

    /// <summary>Shift+Del: removes the selected entered row.</summary>
    [RelayCommand]
    private void DeleteEntry()
    {
        if (SelectedEntry is not { } entry)
            return;
        var index = Entries.IndexOf(entry);
        Entries.Remove(entry);
        SelectedEntry = Entries.Count == 0 ? null : Entries[Math.Min(index, Entries.Count - 1)];
        DocumentChanged();
        RequestFocus("scan");
    }

    private void DocumentChanged()
    {
        _pendingId = null;
        Recount();
    }

    /// <summary>"Diterima sekarang" per PO line and the over-receipt warning.</summary>
    private void Recount()
    {
        foreach (var line in OrderLines)
            line.ReceivingNow = Entries.Where(e => e.Order == line).Sum(e => e.GoodQty + e.DamagedQty);
        var over = OrderLines.Count(l => l.IsOver);
        WarningMessage = over == 0 ? null : $"{over} barang melebihi sisa PO. Tetap boleh disimpan.";
    }

    // ---- save ---------------------------------------------------------------------------------------

    /// <summary>F6 / Simpan: asks first when something exceeds the PO, then saves and prints the Bukti Terima Barang.</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy)
            return;
        if (Order is not { } order)
        {
            StatusMessage = "Pilih PO dulu.";
            RequestFocus("order");
            return;
        }
        if (Entries.Count == 0)
        {
            StatusMessage = "Belum ada barang yang diterima.";
            RequestFocus("scan");
            return;
        }
        if (OrderLines.Where(l => l.IsOver).ToList() is { Count: > 0 } over
            && !_dialogs.Confirm("Qty melebihi sisa PO:\n" + string.Join("\n", over.Select(l => $"- {l.Name}: {l.WarningText}")) +
                                 "\n\nTetap simpan?"))
        {
            RequestFocus("scan");
            return;
        }

        _pendingId ??= Guid.CreateVersion7();
        IsBusy = true;
        try
        {
            var result = await _api.CreateGoodsReceiptAsync(new CreateGoodsReceiptRequest(
                _pendingId.Value, order.Id,
                Entries.Select(e => new GoodsReceiptLineRequest(e.Order.Line.Id, e.GoodQty, e.DamagedQty, e.ExpiryDate, e.Location.Id)).ToList(),
                string.IsNullOrWhiteSpace(SupplierDocNo) ? null : SupplierDocNo.Trim(),
                string.IsNullOrWhiteSpace(NotesText) ? null : NotesText.Trim()));
            _receipts?.PrintGoodsReceipt(result.Receipt);
            Entries.Clear();
            _pendingId = null;
            await ReloadOrderAsync(order.Id, keepEntries: false);
            StatusMessage = null;
            InfoMessage = $"Terima Barang {result.Receipt.Number} tersimpan ({result.Receipt.Lines.Count} baris).";
            PendingSearch = SearchOrdersAsync("", CancellationToken.None);
        }
        catch (NodeApiException ex) when (ex.Code is "node_unreachable")
        {
            StatusMessage = $"{ex.Message} Tekan F6 lagi untuk mengirim ulang penerimaan yang sama (tidak akan tercatat dua kali).";
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
        RequestFocus("scan");
    }

    /// <summary>Esc: closes; with entered rows it asks first.</summary>
    [RelayCommand]
    private void Close()
    {
        if (Entries.Count > 0 && !_dialogs.Confirm("Penerimaan belum disimpan. Tutup dan buang isian ini?"))
        {
            RequestFocus("scan");
            return;
        }
        RaiseCloseRequested();
    }

    public override void RequestClose() => CloseCommand.Execute(null);

    private void RequestFocus(string target) => FocusRequest = new FocusRequest(target, ++_focusSequence);
}
