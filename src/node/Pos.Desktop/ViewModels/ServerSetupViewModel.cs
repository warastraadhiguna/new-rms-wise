using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pos.Desktop.Services;
using Pos.Shared.Install;

namespace Pos.Desktop.ViewModels;

/// <summary>
/// "Cari Server Toko" (Tugas 18c): shown when this PC has no Node Service address yet (left empty in the installer).
/// Searches the LAN at once (Cari Lagi repeats it); the user picks a found server or types the address
/// (e.g. 192.168.1.10 or http://192.168.1.10:5080). The address is tested, then saved, and the app continues.
/// </summary>
public sealed partial class ServerSetupViewModel : ObservableObject
{
    private readonly IServerFinder _finder;
    private readonly Action<string> _save;

    public ServerSetupViewModel(IServerFinder finder, Action<string> save)
    {
        _finder = finder;
        _save = save;
        Initialization = SearchAsync();
    }

    public Task Initialization { get; }

    public ObservableCollection<DiscoveredServer> Servers { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseCommand))]
    private DiscoveredServer? _selectedServer;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseCommand))]
    private string _manualAddress = "";

    [ObservableProperty] private string? _statusMessage;

    [ObservableProperty] private string? _errorMessage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand), nameof(UseCommand))]
    private bool _isBusy;

    /// <summary>The saved address once done (the window closes).</summary>
    [ObservableProperty] private string? _chosenUrl;

    public event EventHandler? Completed;

    /// <summary>"Cari Lagi".</summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task SearchAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        StatusMessage = "Mencari server toko di jaringan...";
        try
        {
            var found = await _finder.FindAsync();
            Servers.Clear();
            foreach (var server in found)
                Servers.Add(server);
            SelectedServer = Servers.FirstOrDefault();
            StatusMessage = Servers.Count == 0
                ? "Server toko tidak ditemukan. Pastikan PC Server menyala dan satu jaringan, atau isi alamatnya."
                : $"{Servers.Count} server ditemukan. Pilih lalu tekan Pakai.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool NotBusy() => !IsBusy;

    /// <summary>"Pakai": the typed address wins over the selected server.</summary>
    [RelayCommand(CanExecute = nameof(CanUse))]
    private async Task UseAsync()
    {
        ErrorMessage = null;
        var url = ManualAddress.Trim().Length > 0 ? Normalize(ManualAddress) : SelectedServer?.Url;
        if (url is null)
        {
            ErrorMessage = "Alamat server tidak valid. Contoh: 192.168.1.10 atau http://192.168.1.10:5080";
            return;
        }
        IsBusy = true;
        try
        {
            if (await _finder.ProbeAsync(url) is { } problem)
            {
                ErrorMessage = problem;
                return;
            }
            _save(url);
            ChosenUrl = url;
            Completed?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanUse() => !IsBusy && (SelectedServer is not null || ManualAddress.Trim().Length > 0);

    /// <summary>"192.168.1.10" → "http://192.168.1.10:5080/"; null when it is not an address.</summary>
    public static string? Normalize(string text)
    {
        var value = text.Trim();
        if (!value.Contains("://", StringComparison.Ordinal))
            value = "http://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
            return null;
        var builder = new UriBuilder(uri) { Path = "/" };
        if (!text.Trim().Contains("://", StringComparison.Ordinal) && uri.IsDefaultPort)
            builder.Port = 5080;
        return builder.Uri.AbsoluteUri;
    }
}
