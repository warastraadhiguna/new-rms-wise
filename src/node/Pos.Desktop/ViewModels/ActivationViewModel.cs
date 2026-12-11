using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pos.Desktop.Services;
using Pos.Shared.Devices;

namespace Pos.Desktop.ViewModels;

/// <summary>A device type the PC can ask for.</summary>
public sealed record DeviceTypeOption(string Code, string Text);

/// <summary>
/// "Aktivasi Perangkat" (Tugas 18b), shown while this PC has no working credential. The user names the PC and picks its
/// type; the request (with this machine's fingerprint and the hash of a claim secret kept on the PC) goes to the Node
/// Service, which forwards it to HQ on the next sync. "Periksa Status" asks the node; once HQ approved, the node hands
/// the credential over once and the app continues to the login. Rejected → the reason is shown and a new request can be
/// sent. The pending request survives a restart. While a request waits, the status is checked by itself every
/// <see cref="PollInterval"/> (the button stays for the impatient).
/// </summary>
public sealed partial class ActivationViewModel : ObservableObject
{
    private readonly INodeApi _api;
    private readonly DeviceState _device;
    private readonly INavigator _navigator;
    private readonly Func<string> _fingerprint;
    private readonly string _machineName;
    private readonly string? _appVersion;
    private readonly Func<CancellationToken, Task> _waitForNextCheck;
    private CancellationTokenSource? _polling;

    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    public ActivationViewModel(INodeApi api, DeviceState device, INavigator navigator,
        Func<string>? fingerprint = null, string? machineName = null, string? appVersion = null,
        Func<CancellationToken, Task>? waitForNextCheck = null)
    {
        _api = api;
        _device = device;
        _navigator = navigator;
        _fingerprint = fingerprint ?? (() => device.Fingerprint);
        _machineName = machineName ?? Environment.MachineName;
        _appVersion = appVersion ?? typeof(ActivationViewModel).Assembly.GetName().Version?.ToString(3);
        _waitForNextCheck = waitForNextCheck ?? (ct => Task.Delay(PollInterval, ct));
        _deviceName = device.Pending?.Name ?? _machineName;
        _selectedType = Types.FirstOrDefault(t => t.Code == device.Pending?.Type) ?? Types[0];
        _errorMessage = device.RejectionMessage;
        if (device.Pending is not null)
        {
            _statusMessage = "Permintaan aktivasi sudah dikirim. Status diperiksa otomatis setiap 10 detik.";
            StartPolling();
        }
    }

    /// <summary>Stops the automatic checks (the window closed).</summary>
    public void StopPolling() => _polling?.Cancel();

    private void StartPolling()
    {
        _polling?.Cancel();
        _polling = new CancellationTokenSource();
        _ = PollAsync(_polling.Token);
    }

    /// <summary>Every <see cref="PollInterval"/> while a request waits; ends when approved, rejected or replaced.</summary>
    private async Task PollAsync(CancellationToken ct)
    {
        try
        {
            while (_device.Pending is not null)
            {
                await _waitForNextCheck(ct);
                ct.ThrowIfCancellationRequested();
                if (!IsBusy)
                    await CheckAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // stopped or replaced by a new request
        }
    }

    public IReadOnlyList<DeviceTypeOption> Types { get; } =
        DeviceTypes.Activatable.Select(t => new DeviceTypeOption(t, DeviceTypes.Text(t))).ToList();

    [ObservableProperty] private string _deviceName;

    [ObservableProperty] private DeviceTypeOption _selectedType;

    [ObservableProperty] private string? _statusMessage;

    [ObservableProperty] private string? _errorMessage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(CheckCommand))]
    private bool _isBusy;

    /// <summary>A request is waiting for HQ: Periksa Status is shown (a new request can still replace it).</summary>
    public bool HasPending => _device.Pending is not null;

    /// <summary>"Kirim Permintaan": a new request (also after a rejection or to replace a lost one).</summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        ErrorMessage = null;
        var name = DeviceName.Trim();
        if (name.Length == 0)
        {
            ErrorMessage = "Isi nama perangkat terlebih dahulu (misalnya Kasir 1).";
            return;
        }
        if (name.Length > DeviceActivationRules.MaxNameLength)
        {
            ErrorMessage = $"Nama perangkat maksimal {DeviceActivationRules.MaxNameLength} karakter.";
            return;
        }

        IsBusy = true;
        try
        {
            var claim = DeviceActivationRules.NewSecret();
            var pending = new PendingActivation(Guid.CreateVersion7(), claim, name, SelectedType.Code);
            _device.SetPending(pending);                 // kept first: a lost answer can still be checked later
            await _api.RequestActivationAsync(new DeviceActivationRequest(
                pending.Id, name, pending.Type, _fingerprint(), DeviceActivationRules.Hash(claim), _machineName, _appVersion));
            Changed();
            StatusMessage = "Permintaan aktivasi terkirim. Admin pusat menyetujuinya di Toko & Gudang → Perangkat; " +
                            "server toko harus online agar permintaan sampai ke pusat. Status diperiksa otomatis setiap 10 detik.";
            StartPolling();
        }
        catch (NodeApiException ex)
        {
            _device.SetPending(null);
            Changed();
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanSend() => !IsBusy;

    /// <summary>"Periksa Status": active → the credential is stored (DPAPI) and the login opens.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        if (_device.Pending is not { } pending)
            return;
        ErrorMessage = null;
        IsBusy = true;
        try
        {
            var status = await _api.CheckActivationAsync(pending.Id, pending.Claim);
            switch (status.Status)
            {
                case DeviceStatus.Active when status.Credential is { } credential:
                    _device.Activate(credential);
                    StatusMessage = "Perangkat aktif.";
                    _navigator.ShowLogin();
                    break;
                case DeviceStatus.Active:
                    // Issued before but not stored here (e.g. the answer was lost): a new request is needed.
                    _device.SetPending(null);
                    ErrorMessage = "Kredensial perangkat ini sudah pernah diberikan dan tidak bisa diberikan lagi. Kirim permintaan baru.";
                    StatusMessage = null;
                    break;
                case DeviceStatus.Rejected or DeviceStatus.Revoked:
                    _device.SetPending(null);
                    ErrorMessage = $"Permintaan aktivasi ditolak pusat{(string.IsNullOrWhiteSpace(status.Notes) ? "." : ": " + status.Notes)} " +
                                   "Perbaiki lalu kirim permintaan baru.";
                    StatusMessage = null;
                    break;
                default:
                    StatusMessage = "Menunggu persetujuan admin pusat. Pastikan server toko online agar permintaan dan keputusan tersinkron.";
                    break;
            }
            Changed();
        }
        catch (NodeApiException ex)
        {
            if (ex.Code == "unknown_activation")
            {
                _device.SetPending(null);
                Changed();
            }
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanCheck() => !IsBusy;

    private void Changed()
    {
        OnPropertyChanged(nameof(HasPending));
    }
}
