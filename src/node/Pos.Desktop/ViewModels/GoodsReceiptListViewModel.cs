using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pos.Desktop.Services;

namespace Pos.Desktop.ViewModels;

/// <summary>One row of Daftar Terima Barang (time already in branch time).</summary>
public sealed record GoodsReceiptListRow(Guid Id, string Number, DateTime LocalTime, string? PurchaseOrderNumber, string? SupplierName,
    string? SupplierDocNo, string CreatedByName, int LineCount, bool HasDamaged)
{
    public string TimeText => LocalTime.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
    public string DamagedText => HasDamaged ? "Ada rusak" : "";
}

/// <summary>A line of the selected receipt in the detail grid.</summary>
public sealed record GoodsReceiptDetailRow(GoodsReceiptLine Line)
{
    public string Code => Line.Sku;
    public string Name => Line.Name;
    public string UnitCode => Line.UnitCode;
    public string GoodText => ReceiptOrderLine.Format(Line.Qty);
    public string DamagedText => Line.DamagedQty == 0 ? "" : ReceiptOrderLine.Format(Line.DamagedQty);
    public string ExpiryText => Line.ExpiryDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";
    public string LocationText => Line.DamagedLocationCode is { } damaged ? $"{Line.LocationCode} / rusak: {damaged}" : Line.LocationCode;
}

/// <summary>
/// "Daftar Terima Barang": this node's receipts in a period (branch dates, default this month), searched by number, PO,
/// supplier or surat jalan. Enter / double-click shows the lines below; F5 reprints the Bukti Terima Barang.
/// </summary>
public sealed partial class GoodsReceiptListViewModel : FormTab
{
    private readonly INodeApi _api;
    private readonly ReceiptService? _receipts;
    private int _focusSequence;

    public GoodsReceiptListViewModel(INodeApi api, ReceiptService? receipts = null, Func<DateOnly>? today = null)
    {
        _api = api;
        _receipts = receipts;
        var now = (today ?? (() => DateOnly.FromDateTime(DateTime.Now)))();
        _fromDate = new DateTime(now.Year, now.Month, 1);
        _toDate = now.ToDateTime(TimeOnly.MinValue);
        Initialization = ShowAsync();
    }

    public override string Title => "Daftar Terima Barang";

    public Task Initialization { get; }

    public ObservableCollection<GoodsReceiptListRow> Rows { get; } = [];
    public ObservableCollection<GoodsReceiptDetailRow> DetailLines { get; } = [];

    [ObservableProperty] private DateTime? _fromDate;
    [ObservableProperty] private DateTime? _toDate;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private GoodsReceiptListRow? _selectedRow;
    [ObservableProperty] private GoodsReceiptInfo? _detail;
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private FocusRequest? _focusRequest;

    /// <summary>"Tampilkan [Enter]".</summary>
    [RelayCommand]
    private async Task ShowAsync()
    {
        if (FromDate is not { } from || ToDate is not { } to)
        {
            StatusMessage = "Isi tanggal Dari dan Sampai.";
            return;
        }
        if (to < from)
        {
            StatusMessage = "Tanggal Sampai lebih awal dari tanggal Dari.";
            return;
        }
        try
        {
            var list = await _api.GetGoodsReceiptsAsync(DateOnly.FromDateTime(from), DateOnly.FromDateTime(to), SearchText.Trim());
            Rows.Clear();
            foreach (var r in list)
            {
                Rows.Add(new GoodsReceiptListRow(r.Id, r.Number, BranchTime.ToLocal(r.ReceivedAt, r.TimeZone), r.PurchaseOrderNumber,
                    r.SupplierName, r.SupplierDocNo, r.CreatedByName, r.LineCount, r.DamagedBaseQty > 0));
            }
            SelectedRow = Rows.FirstOrDefault();
            CountText = $"{Rows.Count} penerimaan";
            StatusMessage = Rows.Count == 0 ? "Tidak ada penerimaan pada periode ini." : null;
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
        FocusRequest = new FocusRequest("rows", ++_focusSequence);
    }

    /// <summary>Enter / double-click: the receipt's lines below the list.</summary>
    [RelayCommand]
    private async Task OpenDetailAsync(GoodsReceiptListRow? row)
    {
        row ??= SelectedRow;
        if (row is null)
            return;
        try
        {
            Detail = await _api.GetGoodsReceiptAsync(row.Id);
            DetailLines.Clear();
            foreach (var line in Detail.Lines)
                DetailLines.Add(new GoodsReceiptDetailRow(line));
            StatusMessage = null;
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    /// <summary>F5: Bukti Terima Barang again (CETAK ULANG).</summary>
    [RelayCommand]
    private async Task ReprintAsync()
    {
        if (SelectedRow is not { } row || _receipts is null)
            return;
        try
        {
            var receipt = Detail?.Id == row.Id ? Detail : await _api.GetGoodsReceiptAsync(row.Id);
            _receipts.PrintGoodsReceipt(receipt, reprint: true);
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void Close() => RaiseCloseRequested();
}
