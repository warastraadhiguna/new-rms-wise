using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pos.Desktop.Services;

namespace Pos.Desktop.ViewModels;

/// <summary>One row of Dokumen Gagal Sinkron (time in branch time).</summary>
public sealed record FailedSyncRow(FailedOutboxItem Item)
{
    private static readonly Dictionary<string, string> DocTypes = new()
    {
        ["SALE"] = "Penjualan", ["SALE_VOID"] = "Void Penjualan", ["SALE_RETURN"] = "Retur", ["CASHIER_SHIFT"] = "Shift Kasir",
        ["CART_CANCELLATION"] = "Batal Transaksi", ["LOCATION_TRANSFER"] = "Mutasi Lokasi", ["STOCK_ADJUSTMENT"] = "Penyesuaian Stok",
    };

    public string TimeText => BranchTime.ToLocal(Item.CreatedAt, Item.TimeZone).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

    public string DocTypeText => DocTypes.GetValueOrDefault(Item.DocType, Item.DocType);

    public string NumberText => Item.Number ?? Item.DocId.ToString()[..13];

    public string StatusText => Item.Status switch
    {
        "failed" => "Ditolak pusat",
        "waiting" => "Menunggu kirim ulang",
        _ => "Antre dikirim",
    };

    public string Reason => Item.LastError ?? "";
}

/// <summary>
/// "Dokumen Gagal Sinkron" (menu Admin, permission sync.manage): outbox documents HQ refused for good or asked to send
/// later, with HQ's reason. "Kirim Ulang [F6]" queues the selected one again (e.g. after the missing master data was
/// added at HQ); nothing is ever deleted here. F5 reloads.
/// </summary>
public sealed partial class FailedSyncViewModel : FormTab
{
    private readonly INodeApi _api;
    private readonly IDialogService _dialogs;

    public FailedSyncViewModel(INodeApi api, IDialogService dialogs)
    {
        _api = api;
        _dialogs = dialogs;
        Initialization = RefreshAsync();
    }

    public override string Title => "Dokumen Gagal Sinkron";

    public Task Initialization { get; }

    public ObservableCollection<FailedSyncRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResendCommand))]
    private FailedSyncRow? _selectedRow;

    [ObservableProperty] private string? _statusMessage;

    [ObservableProperty] private string _countText = "";

    /// <summary>"Muat Ulang [F5]".</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        try
        {
            var items = await _api.GetFailedOutboxAsync();
            Rows.Clear();
            foreach (var item in items)
                Rows.Add(new FailedSyncRow(item));
            SelectedRow = Rows.FirstOrDefault();
            CountText = $"{Rows.Count(r => r.Item.Status == "failed")} ditolak, {Rows.Count(r => r.Item.Status == "waiting")} menunggu";
            StatusMessage = Rows.Count == 0 ? "Tidak ada dokumen gagal sinkron." : null;
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    /// <summary>"Kirim Ulang [F6]": after a confirmation; the row stays listed as "Antre dikirim" until the next sync.</summary>
    [RelayCommand(CanExecute = nameof(CanResend))]
    private async Task ResendAsync()
    {
        if (SelectedRow is not { } row)
            return;
        if (!_dialogs.Confirm($"Kirim ulang {row.DocTypeText} {row.NumberText} ke pusat?\nPastikan penyebabnya sudah diperbaiki di pusat."))
            return;
        try
        {
            var queued = await _api.ResendOutboxAsync(row.Item.OutboxId);
            var index = Rows.IndexOf(row);
            var updated = new FailedSyncRow(queued);
            Rows[index] = updated;
            SelectedRow = updated;
            StatusMessage = $"{row.DocTypeText} {row.NumberText} diantrekan untuk dikirim ulang.";
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    private bool CanResend() => SelectedRow is { Item.Status: "failed" or "waiting" };

    [RelayCommand]
    private void Close() => RaiseCloseRequested();
}
