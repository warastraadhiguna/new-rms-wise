using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pos.Desktop.Configuration;
using Pos.Desktop.Infrastructure;
using Pos.Desktop.Services;
using Pos.Desktop.ViewModels;
using Pos.Desktop.Views;

namespace Pos.Desktop;

/// <summary>Composition root: settings, dependency injection, first window.</summary>
public partial class App : Application
{
    private IHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        var deviceStore = new DpapiDeviceStore(DpapiDeviceStore.DefaultPath);
        if (DevCredentialArgument(e.Args) is { } devCredential)
        {
            // Dev only: the credential printed by "Pos.NodeService add-device" on a *_dev database.
            if (!Pos.Shared.Devices.DeviceActivationRules.TryParse(devCredential, out _, out _))
            {
                MessageBox.Show("Kredensial perangkat tidak valid.", "Aktivasi Perangkat", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }
            deviceStore.Save(new DeviceIdentityData(devCredential, null));
        }

        var settingsStore = new DesktopSettingsStore(DesktopSettingsStore.DefaultPath);
        var loaded = settingsStore.Load();
        if (loaded.NeedsServer)
        {
            // No server address yet: Cari Server Toko (LAN search or typed address), then continue.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var setup = new ServerSetupWindow { DataContext = new ServerSetupViewModel(new UdpServerFinder(), settingsStore.SaveServerUrl) };
            if (setup.ShowDialog() != true)
            {
                Shutdown(0);
                return;
            }
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            loaded = settingsStore.Load();
        }
        if (loaded.Settings is not { } settings)
        {
            MessageBox.Show(loaded.Error, "Konfigurasi Kasir", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
            return;
        }

        var builder = Host.CreateApplicationBuilder();
        var services = builder.Services;
        services.AddSingleton(settings);
        services.AddSingleton<SessionState>();
        services.AddSingleton<IDeviceStore>(deviceStore);
        services.AddSingleton<DeviceState>();
        services.AddSingleton(_ => new HttpClient
        {
            BaseAddress = new Uri(settings.NodeServiceUrl),
            Timeout = TimeSpan.FromSeconds(15),
        });
        services.AddSingleton<INodeApi, NodeApiClient>();
        services.AddSingleton<INavigator, WindowNavigator>();

        services.AddTransient<LoginViewModel>();
        services.AddTransient(sp => new ActivationViewModel(
            sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<DeviceState>(), sp.GetRequiredService<INavigator>()));
        services.AddTransient<OpenShiftViewModel>();
        services.AddSingleton<IDialogService, WpfDialogService>();
        services.AddSingleton<ICartStore>(sp => new FileCartStore(FileCartStore.PathFor(sp.GetRequiredService<DeviceState>().DeviceId)));
        services.AddSingleton<IViewSettingsStore>(_ => new FileViewSettingsStore(FileViewSettingsStore.DefaultPath));
        services.AddSingleton<IReceiptPrinter, WindowsRawPrinter>();
        services.AddSingleton<ILastSaleStore>(sp => new FileLastSaleStore(FileLastSaleStore.PathFor(sp.GetRequiredService<DeviceState>().DeviceId)));
        services.AddSingleton(new ReceiptPrinterSettings(settings.PrinterName, settings.ReceiptWidth));
        services.AddSingleton<ReceiptService>();
        services.AddTransient(sp => new SalesViewModel(
            sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<SessionState>(), sp.GetRequiredService<IDialogService>(),
            sp.GetRequiredService<ICartStore>(), sp.GetRequiredService<IViewSettingsStore>(), sp.GetRequiredService<ReceiptService>()));
        services.AddTransient<Func<SalesViewModel>>(sp => () => sp.GetRequiredService<SalesViewModel>());
        services.AddSingleton<IPreferenceStore<StockTotalViewSettings>>(_ =>
            new FilePreferenceStore<StockTotalViewSettings>("stock-total-view.json", () => new StockTotalViewSettings()));
        services.AddTransient(sp => new StockTotalViewModel(
            sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<IDialogService>(), sp.GetRequiredService<IPreferenceStore<StockTotalViewSettings>>()));
        services.AddTransient(sp => new StockCheckViewModel(sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<IDialogService>()));
        services.AddTransient(sp => new StockCardViewModel(sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<IDialogService>()));
        services.AddTransient(sp => new LocationTransferViewModel(sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<IDialogService>()));
        services.AddTransient(sp => new LocationTransferListViewModel(sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<IDialogService>()));
        services.AddTransient(sp => new MainViewModel(sp.GetRequiredService<SessionState>(), new FormFactories(
            Sales: sp.GetRequiredService<Func<SalesViewModel>>(),
            StockTotal: () => sp.GetRequiredService<StockTotalViewModel>(),
            StockCheck: () => sp.GetRequiredService<StockCheckViewModel>(),
            StockCard: () => sp.GetRequiredService<StockCardViewModel>(),
            LocationTransfer: () => sp.GetRequiredService<LocationTransferViewModel>(),
            LocationTransferList: () => sp.GetRequiredService<LocationTransferListViewModel>(),
            CloseShift: shift => new CloseShiftViewModel(sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<IDialogService>(),
                sp.GetRequiredService<ReceiptService>(), shift, sp.GetRequiredService<SessionState>().User?.Id ?? Guid.Empty),
            SalesList: () => new SalesListViewModel(sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<IDialogService>(),
                sp.GetRequiredService<ReceiptService>(), sp.GetRequiredService<SessionState>()),
            ReturnForm: () => new ReturnFormViewModel(sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<IDialogService>(),
                sp.GetRequiredService<ReceiptService>(), sp.GetRequiredService<SessionState>()),
            ReturnList: () => new ReturnListViewModel(sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<IDialogService>(),
                sp.GetRequiredService<ReceiptService>()),
            FailedSync: () => new FailedSyncViewModel(sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<IDialogService>()),
            GoodsReceipt: () => new GoodsReceiptViewModel(sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<IDialogService>(),
                sp.GetRequiredService<ReceiptService>()),
            GoodsReceiptList: () => new GoodsReceiptListViewModel(sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<ReceiptService>()),
            StockCount: () => new StockCountViewModel(sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<IDialogService>()),
            StockAdjustment: () => new StockAdjustmentViewModel(sp.GetRequiredService<INodeApi>(), sp.GetRequiredService<IDialogService>(),
                sp.GetRequiredService<ReceiptService>()),
            Devices: () => new DeviceListViewModel(sp.GetRequiredService<INodeApi>())),
            sp.GetRequiredService<IDialogService>(), sp.GetRequiredService<INavigator>(),
            new SyncStatusViewModel(sp.GetRequiredService<INodeApi>())));
        services.AddTransient<LoginWindow>();
        services.AddTransient<ActivationWindow>();
        services.AddTransient<OpenShiftWindow>();
        services.AddTransient<MainWindow>();

        _host = builder.Build();
        _host.Start();

        var device = _host.Services.GetRequiredService<DeviceState>();
        var navigator = _host.Services.GetRequiredService<INavigator>();
        // The node refused this PC (revoked by HQ, unknown credential): log out and go back to Aktivasi Perangkat,
        // after the screen that made the call has shown the message.
        device.Rejected += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (MainWindow is ActivationWindow)
                return;
            _host.Services.GetRequiredService<SessionState>().Clear();
            navigator.ShowActivation();
        });
        if (device.IsActivated)
            navigator.ShowLogin();
        else
            navigator.ShowActivation();
    }

    /// <summary>"--set-device-credential &lt;credential&gt;" (dev databases only, see add-device).</summary>
    private static string? DevCredentialArgument(string[] args)
    {
        var index = Array.IndexOf(args, "--set-device-credential");
        return index >= 0 && index + 1 < args.Length ? args[index + 1].Trim() : null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        base.OnExit(e);
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"Terjadi kesalahan yang tidak terduga:\n{e.Exception.Message}\n\nAplikasi tetap berjalan. Jika berulang, hubungi admin.",
            "Kesalahan", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
