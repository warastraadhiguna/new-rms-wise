using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pos.Desktop.Services;

namespace Pos.Desktop.ViewModels;

/// <summary>One row of Perangkat (time in branch time).</summary>
public sealed record DeviceListRow(DeviceActivationItem Item)
{
    public string TimeText => BranchTime.ToLocal(Item.RequestedAt, Item.TimeZone).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

    public string MachineText => Item.AppVersion is null ? Item.MachineName ?? "" : $"{Item.MachineName} (v{Item.AppVersion})";

    public string StatusText => Item.Status == "ACTIVE" && !Item.CredentialIssued ? "Disetujui, belum diambil PC" : Item.StatusText;

    public string Notes => Item.Notes ?? "";
}

/// <summary>
/// "Perangkat" (menu Admin, permission device.view): the activation requests of this node and HQ's decision, so the
/// store admin can see whether a PC is still waiting. Read only: approving, rejecting and revoking happen at HQ. F5 reloads.
/// </summary>
public sealed partial class DeviceListViewModel : FormTab
{
    private readonly INodeApi _api;

    public DeviceListViewModel(INodeApi api)
    {
        _api = api;
        Initialization = RefreshAsync();
    }

    public override string Title => "Perangkat";

    public Task Initialization { get; }

    public ObservableCollection<DeviceListRow> Rows { get; } = [];

    [ObservableProperty] private string? _statusMessage;

    [ObservableProperty] private string _countText = "";

    /// <summary>"Muat Ulang [F5]".</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        try
        {
            var items = await _api.GetDeviceActivationsAsync();
            Rows.Clear();
            foreach (var item in items)
                Rows.Add(new DeviceListRow(item));
            CountText = $"{Rows.Count(r => r.Item.Status == "PENDING")} menunggu, {Rows.Count(r => r.Item.Status == "ACTIVE")} aktif";
            StatusMessage = Rows.Count == 0 ? "Belum ada permintaan aktivasi perangkat." : null;
        }
        catch (NodeApiException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void Close() => RaiseCloseRequested();
}
