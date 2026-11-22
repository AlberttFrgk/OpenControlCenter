using System.Globalization;
using OpenControlCenter.App.Services;
using OpenControlCenter.App.Startup;
using OpenControlCenter.App.ViewModels;
using OpenControlCenter.Services;
using OpenControlCenter.Utility;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using Windows.Foundation;

namespace OpenControlCenter.App;

public partial class App : Application
{
    private readonly LaunchOptions _options;
    private readonly SingleInstance _instance;
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private ServiceProvider? _services;
    private MainWindow? _window;
    private bool _exiting;

    public App(LaunchOptions options, SingleInstance instance)
    {
        _options = options;
        _instance = instance;
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Log.Error(e.Exception, "Unhandled WinUI exception");
            AppLogger.Log("WinUI.UnhandledException", e.Exception);
        };
    }

    public static new App Current => (App)Application.Current;

    public LaunchOptions Options => _options;

    public bool IsExiting => _exiting;

    public bool IsWindowVisible => _window?.AppWindow.IsVisible == true;

    public bool IsLightTheme => _window?.Content is FrameworkElement fe
        ? fe.ActualTheme == ElementTheme.Light
        : RequestedTheme == ApplicationTheme.Light;

    public event Action? WindowVisibilityChanged;

    public event Action? ThemeChanged;

    public void NotifyThemeChanged() => ThemeChanged?.Invoke();

    public IServiceProvider Services => _services ?? throw new InvalidOperationException("Services are not initialized.");

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();
        ConfigureUiDispatcher(dispatcher);

        _services = BuildServices(dispatcher);

        OsdService osd = Services.GetRequiredService<OsdService>();
        OsdOverlay.DisplayHandler = (image, text) => osd.Show(image, text);

        _window = Services.GetRequiredService<MainWindow>();
        _window.AppWindow.Changed += (_, e) =>
        {
            if (e.DidVisibilityChange)
            {
                WindowVisibilityChanged?.Invoke();
            }
        };
        Services.GetRequiredService<WindowSubclassService>().Attach(_window);

        if (!_options.Simulate || _options.Tray)
        {
            Services.GetRequiredService<TrayService>().Initialize();
        }

        _instance.Activated += () => dispatcher.TryEnqueue(ShowMainWindow);

        if (!_options.Minimized)
        {
            _window.Activate();
        }

        if (!_options.Simulate && !await EnsureDriverReadyOnStartupAsync(_window))
        {
            return;
        }

        await Services.GetRequiredService<ShellViewModel>().InitializeAsync();
    }

    private ServiceProvider BuildServices(DispatcherQueue dispatcher)
    {
        string logDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenControlCenter",
            "logs");

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Warning()
            .WriteTo.File(
                Path.Combine(logDir, "app-.log"),
                formatProvider: CultureInfo.InvariantCulture,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7)
            .CreateLogger();

        var services = new ServiceCollection();
        services.AddSingleton(_options);
        services.AddSingleton(dispatcher);

        if (_options.Simulate)
        {
            services.AddSingleton<IClevoHardwareService>(new SimulatedClevoHardwareService(_options.CleanSimulate));
        }
        else
        {
            services.AddSingleton<IClevoHardwareService, ClevoHardwareService>();
        }

        services.AddSingleton<LocService>();
        services.AddSingleton<AppThemeService>();
        services.AddSingleton<OsdService>();
        services.AddSingleton<WindowSubclassService>();
        services.AddSingleton<TrayService>();

        services.AddSingleton<ShellViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<FansViewModel>();
        services.AddSingleton<LightingViewModel>();
        services.AddSingleton<SystemViewModel>();
        services.AddSingleton<SettingsPeerViewModels>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider();
    }

    private static void ConfigureUiDispatcher(DispatcherQueue dispatcher)
    {
        UiDispatcher.PostHandler = action =>
        {
            if (action is null)
            {
                return;
            }
            if (dispatcher.HasThreadAccess)
            {
                action();
            }
            else
            {
                dispatcher.TryEnqueue(() => action());
            }
        };
    }

    public void ShowMainWindow()
    {
        if (_window is null)
        {
            return;
        }

        _window.AppWindow.Show();
        _window.Activate();
    }

    public Task<bool> ConfirmPowerSaverAsync(XamlRoot? xamlRoot = null) =>
        ShowConfirmDialogAsync(
            Services.GetRequiredService<LocService>()["PerfPowerSaverConfirmTitle"],
            Services.GetRequiredService<LocService>()["PerfPowerSaverConfirmMessage"],
            primaryTextKey: "CommonConfirm",
            closeTextKey: "CommonCancel",
            defaultPrimary: false,
            xamlRoot: xamlRoot);

    public async Task<bool> ShowConfirmDialogAsync(
        string title,
        string message,
        string primaryTextKey = "CommonYes",
        string closeTextKey = "CommonCancel",
        bool defaultPrimary = false,
        XamlRoot? xamlRoot = null)
    {
        if (_exiting || !await _dialogGate.WaitAsync(0))
        {
            return false;
        }

        try
        {
            XamlRoot? root = xamlRoot ?? _window?.Content?.XamlRoot;
            if (root is null)
            {
                return false;
            }

            LocService loc = Services.GetRequiredService<LocService>();
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = title,
                Content = new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = loc[primaryTextKey],
                CloseButtonText = loc[closeTextKey],
                DefaultButton = defaultPrimary ? ContentDialogButton.Primary : ContentDialogButton.Close,
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    public async Task<ContentDialogResult?> ShowThreeWayDialogAsync(
        string title,
        string message,
        string primaryTextKey,
        string secondaryTextKey,
        string closeTextKey = "CommonCancel",
        ContentDialogButton defaultButton = ContentDialogButton.Close,
        XamlRoot? xamlRoot = null)
    {
        if (_exiting || !await _dialogGate.WaitAsync(0))
        {
            return null;
        }

        try
        {
            XamlRoot? root = xamlRoot ?? _window?.Content?.XamlRoot;
            if (root is null)
            {
                return null;
            }

            LocService loc = Services.GetRequiredService<LocService>();
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = title,
                Content = new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = loc[primaryTextKey],
                SecondaryButtonText = loc[secondaryTextKey],
                CloseButtonText = loc[closeTextKey],
                DefaultButton = defaultButton,
            };
            return await dialog.ShowAsync();
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    public async Task ShowAlertDialogAsync(
        string title,
        string message,
        string closeTextKey = "CommonClose",
        XamlRoot? xamlRoot = null)
    {
        if (_exiting)
        {
            return;
        }

        await _dialogGate.WaitAsync();
        try
        {
            XamlRoot? root = xamlRoot ?? _window?.Content?.XamlRoot;
            if (root is null)
            {
                return;
            }

            LocService loc = Services.GetRequiredService<LocService>();
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = title,
                Content = new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                },
                CloseButtonText = loc[closeTextKey],
                DefaultButton = ContentDialogButton.Close,
            };
            await dialog.ShowAsync();
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    private async Task<bool> EnsureDriverReadyOnStartupAsync(MainWindow window)
    {
        IClevoHardwareService hardware = Services.GetRequiredService<IClevoHardwareService>();
        if (await Task.Run(() => hardware.IsDriverWorking()))
        {
            return true;
        }

        ShowMainWindow();
        await window.WaitForLoadedAsync();

        LocService loc = Services.GetRequiredService<LocService>();
        bool install = await ShowConfirmDialogAsync(
            loc["DlgDriverSetupTitle"],
            loc["DlgDriverSetupMsg"],
            primaryTextKey: "CommonYes",
            closeTextKey: "CommonNo",
            defaultPrimary: true);

        if (!install)
        {
            Quit();
            return false;
        }

        if (!Program.IsAdministrator())
        {
            if (Program.TryRelaunchElevated(_options))
            {
                Quit();
                return false;
            }

            await ShowAlertDialogAsync(loc["DlgDriverErrorTitle"], loc["DlgDriverUninstallErr"]);
            Quit();
            return false;
        }

        bool rebootRequired = false;
        bool installed = await RunWithBusyDialogAsync(
            loc["SettingsDriverTitle"],
            loc["SettingsDriverInstalling"],
            () => hardware.InstallDriver(out rebootRequired, force: false));

        if (!installed)
        {
            await ShowAlertDialogAsync(loc["DlgDriverErrorTitle"], loc["DlgDriverErrorMsg"]);
            Quit();
            return false;
        }

        await Task.Run(() => hardware.SetRunAtStartup(true));

        bool restartNow = await ShowConfirmDialogAsync(
            loc["DlgDriverInstalledTitle"],
            loc["DlgDriverInstalledMsg"],
            primaryTextKey: "CommonYes",
            closeTextKey: "CommonNo",
            defaultPrimary: true);

        if (restartNow)
        {
            await Task.Run(() => hardware.RestartComputer());
            await Task.Delay(1000);
            Quit();
            return false;
        }

        bool workingNow = !rebootRequired && await Task.Run(() => hardware.IsDriverWorking());
        if (!workingNow)
        {
            Quit();
            return false;
        }

        return true;
    }

    private async Task<T> RunWithBusyDialogAsync<T>(string title, string message, Func<T> work, XamlRoot? xamlRoot = null)
    {
        await _dialogGate.WaitAsync();
        try
        {
            XamlRoot? root = xamlRoot ?? _window?.Content?.XamlRoot;
            if (root is null)
            {
                return await Task.Run(work);
            }

            bool busy = true;
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = title,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 14,
                    Children =
                    {
                        new ProgressRing { Width = 24, Height = 24, IsActive = true },
                        new TextBlock
                        {
                            Text = message,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextWrapping = TextWrapping.Wrap,
                            MaxWidth = 340,
                        },
                    },
                },
            };
            dialog.Closing += (_, e) =>
            {
                if (busy)
                {
                    e.Cancel = true;
                }
            };

            IAsyncOperation<ContentDialogResult> dialogOp = dialog.ShowAsync();
            try
            {
                return await Task.Run(work);
            }
            finally
            {
                busy = false;
                dialog.Hide();
                await dialogOp;
            }
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    public void Quit()
    {
        if (_exiting)
        {
            return;
        }
        _exiting = true;

        if (_services is { } services)
        {
            CloseSafe(() => Services.GetRequiredService<TrayService>());
            CloseSafe(() => Services.GetRequiredService<WindowSubclassService>());
            CloseSafe(() => Services.GetRequiredService<OsdService>());
            CloseSafe(() => Services.GetRequiredService<LocService>());

            try
            {
                Services.GetRequiredService<IClevoHardwareService>().ShutdownHardware();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ShutdownHardware failed during quit");
            }

            CloseSafe(() => services);
        }

        Log.CloseAndFlush();
        Exit();
    }

    private static void CloseSafe<T>(Func<T> factory) where T : IDisposable
    {
        try
        {
            factory().Dispose();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Closing {Type} failed", typeof(T).Name);
        }
    }
}
