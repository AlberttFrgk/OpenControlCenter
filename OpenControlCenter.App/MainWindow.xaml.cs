using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using OpenControlCenter.App.Helpers;
using OpenControlCenter.App.Services;
using OpenControlCenter.Services;
using OpenControlCenter.App.ViewModels;
using OpenControlCenter.App.Views;
using CommunityToolkit.WinUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace OpenControlCenter.App;

public sealed partial class MainWindow : Window
{
    private const string SettingsPageKey = "settings";
    private const string NavSettingsLocKey = "NavSettings";

    private static readonly Dictionary<string, Type> Pages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dashboard"] = typeof(DashboardPage),
        ["performance"] = typeof(PerformancePage),
        ["fans"] = typeof(FansPage),
        ["lighting"] = typeof(LightingPage),
        ["battery"] = typeof(BatteryPage),
        ["system"] = typeof(SystemPage),
        [SettingsPageKey] = typeof(SettingsPage),
    };

    private const uint WmSetIcon = 0x0080;
    private const int SmCxIcon = 11;
    private const int SmCyIcon = 12;
    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;

    private readonly AppThemeService _themeService;
    private Type? _failedPage;
    private DispatcherQueueTimer? _simNavTimer;
    private bool _simNavBusy;
    private nint _taskbarBigIcon;
    private nint _taskbarSmallIcon;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint CopyIcon(nint hIcon);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    public MainWindow(ShellViewModel shell, LocService loc, AppThemeService themeService)
    {
        Shell = shell;
        Loc = loc;
        _themeService = themeService;

        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppTitleBar.Loaded += (_, _) =>
        {
            MatchNavigationText();
            FixTitleBarRightInset();
        };
        AppTitleBar.SizeChanged += (_, _) => DispatcherQueue.TryEnqueue(FixTitleBarRightInset);
        ApplyTaskbarIcon();
        Closed += (_, _) => ReleaseTaskbarIcons();
        PlaceWindow();

        _themeService.ApplyToWindow(this, RootGrid);
        _themeService.ThemeApplied += _ => DispatcherQueue.TryEnqueue(() =>
        {
            _themeService.ApplyToWindow(this, RootGrid);
            App.Current.NotifyThemeChanged();
        });
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            _themeService.ApplyTitleBarButtonColors(this, RootGrid);
            App.Current.NotifyThemeChanged();
        };
        _locChangedHandler();
        Loc.Changed += () => DispatcherQueue.TryEnqueue(_locChangedHandler);

        AppWindow.Closing += OnClosing;
        ContentFrame.NavigationFailed += OnNavigationFailed;
        ContentFrame.Navigated += (_, _) => NavigationFailedBar.IsOpen = false;

        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.IsReady) && shell.IsReady)
            {
                SelectInitialPage();
                if (App.Current.Options.Simulate)
                {
                    StartSimulationNavWatcher();
                }
            }
        };

        if (shell.IsReady)
        {
            SelectInitialPage();
            if (App.Current.Options.Simulate)
            {
                StartSimulationNavWatcher();
            }
        }
    }

    public ShellViewModel Shell { get; }

    public LocService Loc { get; }

    public Task WaitForLoadedAsync()
    {
        if (RootGrid.IsLoaded && RootGrid.XamlRoot is not null)
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLoaded(object sender, RoutedEventArgs e)
        {
            RootGrid.Loaded -= OnLoaded;
            tcs.TrySetResult();
        }
        RootGrid.Loaded += OnLoaded;
        return tcs.Task;
    }

    private void _locChangedHandler()
    {
        if (Nav.SettingsItem is NavigationViewItem settingsItem)
        {
            settingsItem.Content = Loc[NavSettingsLocKey];
        }
        string brand = Loc["NavBrand"];
        Title = brand;
        AppTitleBar.Title = brand;
    }

    private void ApplyTaskbarIcon()
    {
        using Stream? stream = EmbeddedAssets.OpenIconStream();
        if (stream is null)
        {
            return;
        }

        int bigW = Math.Max(32, GetSystemMetrics(SmCxIcon));
        int bigH = Math.Max(32, GetSystemMetrics(SmCyIcon));
        int smallW = Math.Max(16, GetSystemMetrics(SmCxSmIcon));
        int smallH = Math.Max(16, GetSystemMetrics(SmCySmIcon));

        using var bigIcon = new System.Drawing.Icon(stream, new System.Drawing.Size(bigW, bigH));
        stream.Position = 0;
        using var smallIcon = new System.Drawing.Icon(stream, new System.Drawing.Size(smallW, smallH));

        ReleaseTaskbarIcons();
        _taskbarBigIcon = CopyIcon(bigIcon.Handle);
        _taskbarSmallIcon = CopyIcon(smallIcon.Handle);

        // Target only the taskbar/Alt+Tab icon so the custom <TitleBar> keeps no window icon.
        if (_taskbarBigIcon != 0)
        {
            AppWindow.SetTaskbarIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(_taskbarBigIcon));
        }

        nint hwnd = WindowNative.GetWindowHandle(this);
        if (hwnd == 0)
        {
            return;
        }

        if (_taskbarBigIcon != 0)
        {
            SendMessageW(hwnd, WmSetIcon, 1, _taskbarBigIcon);
        }

        if (_taskbarSmallIcon != 0)
        {
            SendMessageW(hwnd, WmSetIcon, 0, _taskbarSmallIcon);
        }
    }

    private void ReleaseTaskbarIcons()
    {
        if (_taskbarBigIcon != 0)
        {
            DestroyIcon(_taskbarBigIcon);
            _taskbarBigIcon = 0;
        }

        if (_taskbarSmallIcon != 0)
        {
            DestroyIcon(_taskbarSmallIcon);
            _taskbarSmallIcon = 0;
        }
    }

    private void PlaceWindow()
    {
        uint dpi = GetDpiForWindow(WindowNative.GetWindowHandle(this));
        RectInt32 work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        ScaledWindowBounds bounds = WindowScalingMath.ComputeInitialBounds(work.Width, work.Height, dpi);

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = bounds.MinWidth;
            presenter.PreferredMinimumHeight = bounds.MinHeight;
        }

        AppWindow.MoveAndResize(new RectInt32(
            work.X + (work.Width - bounds.Width) / 2,
            work.Y + (work.Height - bounds.Height) / 2,
            bounds.Width,
            bounds.Height));
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (App.Current.IsExiting)
        {
            return;
        }

        if (!App.Current.Options.Simulate && Shell.IsReady)
        {
            args.Cancel = true;
            AppWindow.Hide();
            return;
        }

        args.Cancel = true;
        App.Current.Quit();
    }

    private void SelectInitialPage() =>
        NavigateTo(App.Current.Options.Page?.ToLowerInvariant() ?? "dashboard");

    public void NavigateTo(string page)
    {
        if (string.Equals(page, SettingsPageKey, StringComparison.OrdinalIgnoreCase))
        {
            if (Nav.SettingsItem is NavigationViewItem settingsItem)
            {
                settingsItem.Content = Loc[NavSettingsLocKey];
                Nav.SelectedItem = settingsItem;
                return;
            }

            ContentFrame.Navigate(typeof(SettingsPage));
            void SelectWhenReady(object? sender, object e)
            {
                if (Nav.SettingsItem is not NavigationViewItem item)
                {
                    return;
                }
                Nav.LayoutUpdated -= SelectWhenReady;
                item.Content = Loc[NavSettingsLocKey];
                Nav.SelectedItem = item;
            }
            Nav.LayoutUpdated += SelectWhenReady;
            return;
        }

        NavigationViewItem? target = Nav.MenuItems
            .OfType<NavigationViewItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, page, StringComparison.OrdinalIgnoreCase));

        Nav.SelectedItem = target ?? Nav.MenuItems[0];
    }

    private void OnNavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected && sender.SettingsItem is NavigationViewItem settingsItem)
        {
            string navSettings = Loc[NavSettingsLocKey];
            if (!Equals(settingsItem.Content, navSettings))
            {
                settingsItem.Content = navSettings;
            }
        }

        string? tag = args.IsSettingsSelected ? SettingsPageKey : (args.SelectedItem as NavigationViewItem)?.Tag as string;
        if (tag is not null && Pages.TryGetValue(tag, out Type? type) && ContentFrame.CurrentSourcePageType != type)
        {
            ContentFrame.Navigate(type, null, args.RecommendedNavigationTransitionInfo ?? new EntranceNavigationTransitionInfo());
        }
    }

    private void OnNavigationFailed(object sender, Microsoft.UI.Xaml.Navigation.NavigationFailedEventArgs e)
    {
        OpenControlCenter.Utility.AppLogger.Log("MainWindow.OnNavigationFailed", e.Exception);
        e.Handled = true;
        _failedPage = e.SourcePageType;
        NavigationFailedBar.Title = Loc["CommonNotice"];
        NavigationFailedBar.Message = e.Exception.Message;
        NavigationFailedBar.IsOpen = true;
    }

    private void OnNavigationRetry(object sender, RoutedEventArgs e)
    {
        NavigationFailedBar.IsOpen = false;
        if (_failedPage is { } page)
        {
            ContentFrame.Navigate(page);
        }
    }

    private void OnNoticeClosed(InfoBar sender, object args)
    {
        if (sender.DataContext is ShellNotice notice)
        {
            Shell.DismissNoticeCommand.Execute(notice);
        }
    }

    private void OnNoticeActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ShellNotice { CanNavigateToSettings: true } })
        {
            NavigateTo(SettingsPageKey);
        }
    }

    private void OnPaneToggleRequested(TitleBar sender, object args) => Nav.IsPaneOpen = !Nav.IsPaneOpen;

    private void MatchNavigationText()
    {
        if (AppTitleBar.FindDescendant("PART_TitleText") is TextBlock title)
        {
            title.Style = (Style)Application.Current.Resources["BodyTextBlockStyle"];
        }
    }

    // WinUI TitleBar in WindowsAppSDK 2.x assigns RightInset in raw pixels to the DIP-based right padding column,
    // leaving a DPI-scaled gap left of the minimize button (e.g. 171 DIP instead of 136.8 DIP at 125%).
    private void FixTitleBarRightInset()
    {
        if (AppTitleBar.FindDescendant("PART_LayoutRoot") is not Grid layoutRoot || layoutRoot.ColumnDefinitions.Count <= 11)
        {
            return;
        }

        double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
        if (scale <= 0)
        {
            return;
        }

        double targetRight = AppWindow.TitleBar.RightInset / scale;
        layoutRoot.ColumnDefinitions[10].Width = new GridLength(0);
        if (Math.Abs(layoutRoot.ColumnDefinitions[11].Width.Value - targetRight) > 0.5)
        {
            layoutRoot.ColumnDefinitions[11].Width = new GridLength(targetRight);
        }
    }

    private void StartSimulationNavWatcher()
    {
        string simDir = Path.Combine(Path.GetTempPath(), "ClevoSim");
        Directory.CreateDirectory(simDir);
        string navFile = Path.Combine(simDir, "nav.txt");
        string doneFile = Path.Combine(simDir, "nav_done.txt");
        string langFile = Path.Combine(simDir, "lang.txt");

        _simNavTimer = DispatcherQueue.CreateTimer();
        _simNavTimer.Interval = TimeSpan.FromMilliseconds(100);
        _simNavTimer.Tick += async (_, _) => await ProcessSimNavTickAsync(navFile, doneFile, langFile);
        _simNavTimer.Start();
    }

    private async Task ProcessSimNavTickAsync(string navFile, string doneFile, string langFile)
    {
        if (_simNavBusy)
        {
            return;
        }

        _simNavBusy = true;
        try
        {
            ApplyPendingSimLanguage(langFile);
            if (!File.Exists(navFile))
            {
                return;
            }

            string page = (await File.ReadAllTextAsync(navFile)).Trim().ToLowerInvariant();
            File.Delete(navFile);
            if (!string.IsNullOrEmpty(page))
            {
                await HandleSimNavigationCommandAsync(page);
            }
            await Task.Delay(700);
            await File.WriteAllTextAsync(doneFile, page);
        }
        catch (IOException)
        {
            // Transient write contention from external automation; retry next tick.
        }
        finally
        {
            _simNavBusy = false;
        }
    }

    private void ApplyPendingSimLanguage(string langFile)
    {
        if (!File.Exists(langFile))
        {
            return;
        }

        string code = File.ReadAllText(langFile).Trim();
        File.Delete(langFile);
        if (!string.IsNullOrWhiteSpace(code))
        {
            Loc.SetLanguage(code);
        }
    }

    private async Task HandleSimNavigationCommandAsync(string page)
    {
        switch (page)
        {
            case "settings-about":
                await NavigateToSettingsSimAsync(expandAbout: true);
                break;
            case SettingsPageKey:
                await NavigateToSettingsSimAsync(expandAbout: false);
                break;
            case "lighting-effects":
            case "lighting-static":
            case "lighting-static-presets":
                await NavigateToLightingSimAsync(page);
                break;
            case "tray-menu":
                App.Current.Services.GetRequiredService<TrayService>().ShowContextMenu();
                break;
            default:
                if (page.StartsWith("snap:", StringComparison.OrdinalIgnoreCase))
                {
                    await CaptureSimSnapshotAsync(page["snap:".Length..]);
                }
                else
                {
                    NavigateTo(page);
                }
                break;
        }
    }

    private async Task NavigateToSettingsSimAsync(bool expandAbout)
    {
        NavigateTo(SettingsPageKey);
        await Task.Delay(expandAbout ? 350 : 250);
        if (ContentFrame.Content is not SettingsPage)
        {
            ContentFrame.Navigate(typeof(SettingsPage));
            if (expandAbout)
            {
                await Task.Delay(350);
            }
        }
        if (expandAbout && ContentFrame.Content is SettingsPage sp)
        {
            sp.ExpandAboutAndScroll();
        }
    }

    private async Task NavigateToLightingSimAsync(string page)
    {
        NavigateTo("lighting");
        await Task.Delay(300);
        if (ContentFrame.Content is LightingPage lp)
        {
            lp.ViewModel.LightingTabIndex = page == "lighting-effects" ? 1 : 0;
            if (page == "lighting-static-presets")
            {
                await Task.Delay(150);
                lp.ScrollToPresets();
            }
        }
    }

    private async Task CaptureSimSnapshotAsync(string outPath)
    {
        var rtb = new RenderTargetBitmap();
        await rtb.RenderAsync(RootGrid);
        IBuffer pixels = await rtb.GetPixelsAsync();
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        using FileStream fs = File.Create(outPath);
        using IRandomAccessStream ras = fs.AsRandomAccessStream();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ras);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            (uint)rtb.PixelWidth,
            (uint)rtb.PixelHeight,
            96,
            96,
            pixels.ToArray());
        await encoder.FlushAsync();
    }
}
