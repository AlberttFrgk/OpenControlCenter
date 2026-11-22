using System.Runtime.InteropServices;
using OpenControlCenter.App.Helpers;
using OpenControlCenter.Controls;
using OpenControlCenter.Services;
using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Serilog;
using Windows.Foundation;
using Windows.Graphics;
using WinRT.Interop;

namespace OpenControlCenter.App.Services;

/// <summary>Notification-area icon with live thermal tooltip and quick controls for all 5 fan modes, power modes, and keyboard backlight.</summary>
public sealed class TrayService : IDisposable
{
    private const int ToolTipLimit = 127;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpFrameChanged = 0x0020;
    private const uint LwaAlpha = 0x00000002;
    private const int SwHide = 0;
    private const int SwShow = 5;
    private static readonly nint WsPopup = unchecked((nint)0x80000000L);
    private static readonly nint WsCaption = 0x00C00000;
    private static readonly nint WsThickFrame = 0x00040000;
    private static readonly nint WsMinimizeBox = 0x00020000;
    private static readonly nint WsMaximizeBox = 0x00010000;
    private static readonly nint WsSysMenu = 0x00080000;
    private static readonly nint WsExTopMost = 0x00000008;
    private static readonly nint WsExToolWindow = 0x00000080;
    private static readonly nint WsExLayered = 0x00080000;

    [StructLayout(LayoutKind.Sequential)]
    private struct WinPoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out WinPoint lpPoint);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("comctl32.dll", CharSet = CharSet.Unicode)]
    private static extern int LoadIconWithScaleDown(nint hInst, string pszName, int cx, int cy, out nint phico);

    private enum TrayFanOption
    {
        Auto,
        Max,
        AntiDust,
        MaxQ,
        Custom
    }

    private readonly IClevoHardwareService _hardware;
    private readonly LocService _loc;
    private readonly AppThemeService _themeService;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _pollTimer;
    private readonly List<(TrayFanOption Option, RadioMenuFlyoutItem Item)> _fanModeItems = new();
    private readonly List<(PowerMode.Mode Mode, RadioMenuFlyoutItem Item)> _powerModeItems = new();

    private TaskbarIcon? _icon;
    private System.Drawing.Icon? _trayIcon;
    private nint _trayIconHandle;
    private MenuFlyout? _menu;
    private Window? _menuHostWindow;
    private Grid? _menuHostRoot;
    private nint _menuHostHwnd;
    private bool _pendingOpenAfterLoad;
    private MenuFlyoutItem? _openItem;
    private MenuFlyoutSubItem? _fanSubmenu;
    private MenuFlyoutSubItem? _powerSubmenu;
    private ToggleMenuFlyoutItem? _backlightItem;
    private MenuFlyoutItem? _exitItem;

    public TrayService(
        IClevoHardwareService hardware,
        LocService loc,
        AppThemeService themeService,
        DispatcherQueue dispatcher)
    {
        _hardware = hardware;
        _loc = loc;
        _themeService = themeService;
        _dispatcher = dispatcher;
        _pollTimer = _dispatcher.CreateTimer();
        _pollTimer.Interval = TimeSpan.FromSeconds(2);
        _pollTimer.Tick += (_, _) => UpdateTooltip();
    }

    public void Initialize()
    {
        if (_icon is not null)
        {
            return;
        }

        _menu = BuildMenu();
        _trayIcon = LoadCrispTrayIcon();

        _icon = new TaskbarIcon
        {
            ToolTipText = _loc["NavBrand"],
            Icon = _trayIcon,
            MenuActivation = PopupActivationMode.None,
            NoLeftClickDelay = true,
            LeftClickCommand = new RelayCommand(() => App.Current.ShowMainWindow()),
            RightClickCommand = new RelayCommand(ShowContextMenu)
        };
        if (_trayIcon is null)
        {
            string fallbackIconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "main_icon.ico");
            if (File.Exists(fallbackIconPath))
            {
                _icon.IconSource = new BitmapImage(new Uri(fallbackIconPath));
            }
        }
        try
        {
            _icon.ForceCreate(false);
        }
        catch (Exception ex)
        {
            // Shell_TrayWnd may be unavailable during early startup or headless test sessions; TaskbarCreated will retry.
            Log.Warning(ex, "TrayIcon ForceCreate deferred");
        }

        _loc.Changed += OnLanguageChanged;
        _themeService.ThemeApplied += OnThemeApplied;
        _hardware.FanProfileChanged += OnHardwareChanged;
        _hardware.PowerProfileChanged += OnPowerChanged;
        _hardware.BacklightChanged += OnStateChanged;
        _hardware.HardwareStateChanged += OnStateChanged;

        UpdateTooltip();
        _pollTimer.Start();
    }

    private MenuFlyout BuildMenu()
    {
        var menu = new MenuFlyout
        {
            ShouldConstrainToRootBounds = false,
            Placement = FlyoutPlacementMode.TopEdgeAlignedLeft
        };

        _openItem = new MenuFlyoutItem { Text = _loc["TrayOpen"] };
        _openItem.Click += (_, _) => App.Current.ShowMainWindow();
        menu.Items.Add(_openItem);
        menu.Items.Add(new MenuFlyoutSeparator());

        _fanSubmenu = new MenuFlyoutSubItem { Text = _loc["TrayFanProfile"] };
        AddFanModeItem(_fanSubmenu, TrayFanOption.Auto, "FanAuto");
        AddFanModeItem(_fanSubmenu, TrayFanOption.Max, "FanMax");
        AddFanModeItem(_fanSubmenu, TrayFanOption.AntiDust, "FanAntiDust");
        AddFanModeItem(_fanSubmenu, TrayFanOption.MaxQ, "FanMaxQ");
        AddFanModeItem(_fanSubmenu, TrayFanOption.Custom, "FanCustom");
        menu.Items.Add(_fanSubmenu);

        _powerSubmenu = new MenuFlyoutSubItem { Text = _loc["TrayPerfProfile"] };
        AddPowerModeItem(_powerSubmenu, PowerMode.Mode.Quiet, "PerfQuiet");
        AddPowerModeItem(_powerSubmenu, PowerMode.Mode.Powersaving, "PerfPowerSaver");
        AddPowerModeItem(_powerSubmenu, PowerMode.Mode.Performance, "PerfPerformance");
        AddPowerModeItem(_powerSubmenu, PowerMode.Mode.Entertainment, "PerfEntertainment");
        menu.Items.Add(_powerSubmenu);

        _backlightItem = new ToggleMenuFlyoutItem { Text = _loc["KbBacklightHeader"] };
        _backlightItem.Click += (_, _) =>
        {
            try
            {
                _hardware.SetBacklightOn(_backlightItem.IsChecked);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Tray backlight toggle failed");
            }
        };
        menu.Items.Add(_backlightItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        _exitItem = new MenuFlyoutItem { Text = _loc["TrayExit"] };
        _exitItem.Click += (_, _) => App.Current.Quit();
        menu.Items.Add(_exitItem);

        menu.Opening += (_, _) => SyncMenuStates();
        menu.Closed += (_, _) => HideMenuHost();
        SyncMenuStates();
        return menu;
    }

    private void EnsureMenuHost()
    {
        if (_menuHostWindow is not null)
        {
            return;
        }

        _menuHostRoot = new Grid
        {
            Background = new SolidColorBrush(Colors.Transparent),
            RequestedTheme = _themeService.ElementTheme
        };
        _menuHostRoot.Loaded += (_, _) =>
        {
            if (_pendingOpenAfterLoad)
            {
                _pendingOpenAfterLoad = false;
                _dispatcher.TryEnqueue(ShowFlyoutAtHost);
            }
        };

        _menuHostWindow = new Window { Content = _menuHostRoot };
        _menuHostHwnd = WindowNative.GetWindowHandle(_menuHostWindow);

        AppWindow appWindow = _menuHostWindow.AppWindow;
        try
        {
            appWindow.IsShownInSwitchers = false;
        }
        catch (Exception ex) when (ex is NotImplementedException or COMException)
        {
            // Shell_TrayWnd / switcher list may be unavailable in early startup or headless sessions; WsExToolWindow already excludes the host.
        }
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = true;
            presenter.SetBorderAndTitleBar(false, false);
        }

        nint style = GetWindowLongPtr(_menuHostHwnd, GwlStyle);
        style &= ~(WsCaption | WsThickFrame | WsMinimizeBox | WsMaximizeBox | WsSysMenu);
        style |= WsPopup;
        SetWindowLongPtr(_menuHostHwnd, GwlStyle, style);

        nint exStyle = GetWindowLongPtr(_menuHostHwnd, GwlExStyle);
        exStyle |= WsExToolWindow | WsExLayered | WsExTopMost;
        SetWindowLongPtr(_menuHostHwnd, GwlExStyle, exStyle);

        SetWindowPos(_menuHostHwnd, 0, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoZOrder | SwpFrameChanged);
        // Invisible 1x1 anchor window; MenuFlyout opens in an independent windowed popup (ShouldConstrainToRootBounds = false).
        SetLayeredWindowAttributes(_menuHostHwnd, 0, 0, LwaAlpha);

        _menuHostWindow.Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                _pendingOpenAfterLoad = false;
                _menu?.Hide();
                HideMenuHost();
            }
        };
    }

    internal void ShowContextMenu()
    {
        if (!_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(ShowContextMenu);
            return;
        }

        if (_icon is null)
        {
            return;
        }

        _menu ??= BuildMenu();
        SyncMenuStates();

        if (!GetCursorPos(out WinPoint pt))
        {
            RectInt32 workArea = DisplayArea.Primary.WorkArea;
            pt = new WinPoint
            {
                X = workArea.X + Math.Max(0, workArea.Width - 360),
                Y = workArea.Y + Math.Max(0, workArea.Height - 36)
            };
        }

        EnsureMenuHost();
        if (_menuHostRoot is not null)
        {
            _menuHostRoot.RequestedTheme = _themeService.ElementTheme;
        }

        _menuHostWindow!.AppWindow.MoveAndResize(new RectInt32(pt.X, pt.Y, 1, 1));
        ShowWindow(_menuHostHwnd, SwShow);
        SetForegroundWindow(_menuHostHwnd);
        _menuHostWindow.Activate();

        if (_menuHostRoot!.IsLoaded && _menuHostRoot.XamlRoot is not null)
        {
            _pendingOpenAfterLoad = false;
            ShowFlyoutAtHost();
        }
        else
        {
            _pendingOpenAfterLoad = true;
        }
    }

    private void ShowFlyoutAtHost()
    {
        if (_menu is null || _menuHostRoot is null || !_menuHostRoot.IsLoaded || _menuHostRoot.XamlRoot is null)
        {
            return;
        }

        _menu.Hide();
        _menu.ShowAt(_menuHostRoot, new FlyoutShowOptions
        {
            Position = new Point(0, 0),
            Placement = FlyoutPlacementMode.TopEdgeAlignedLeft,
            ShowMode = FlyoutShowMode.Standard
        });
    }

    private void HideMenuHost()
    {
        _pendingOpenAfterLoad = false;
        if (_menuHostHwnd != 0)
        {
            ShowWindow(_menuHostHwnd, SwHide);
        }
    }

    private void AddFanModeItem(MenuFlyoutSubItem parent, TrayFanOption option, string locKey)
    {
        var item = new RadioMenuFlyoutItem { Text = _loc[locKey], GroupName = "tray_fan_mode" };
        item.Click += (_, _) =>
        {
            try
            {
                switch (option)
                {
                    case TrayFanOption.Auto:
                        _hardware.SetFanMode(Fan.Mode.Auto);
                        break;
                    case TrayFanOption.Max:
                        _hardware.SetFanMode(Fan.Mode.Max);
                        break;
                    case TrayFanOption.AntiDust:
                        _hardware.TriggerAntiDust();
                        break;
                    case TrayFanOption.MaxQ:
                        _hardware.SetFanMode(Fan.Mode.MaxQ);
                        break;
                    case TrayFanOption.Custom:
                        _hardware.SetFanMode(Fan.Mode.Custom);
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Tray fan mode switch failed");
            }
        };
        _fanModeItems.Add((option, item));
        parent.Items.Add(item);
    }

    private void AddPowerModeItem(MenuFlyoutSubItem parent, PowerMode.Mode mode, string locKey)
    {
        var item = new RadioMenuFlyoutItem { Text = _loc[locKey], GroupName = "tray_power_mode" };
        item.Click += async (_, _) =>
        {
            try
            {
                await OnTrayPowerModeClickedAsync(mode);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Tray power mode switch failed");
            }
        };
        _powerModeItems.Add((mode, item));
        parent.Items.Add(item);
    }

    private async Task OnTrayPowerModeClickedAsync(PowerMode.Mode mode)
    {
        if (mode == PowerMode.Mode.Powersaving
            && _hardware.GetSystemControlSnapshot().PowerMode != PowerMode.Mode.Powersaving)
        {
            App.Current.ShowMainWindow();
            bool confirmed = await App.Current.ConfirmPowerSaverAsync();
            if (!confirmed)
            {
                SyncMenuStates();
                return;
            }
        }

        if (_hardware.IsSimulated)
        {
            _hardware.SetPowerMode(mode);
        }
        else
        {
            _ = Task.Run(() =>
            {
                try
                {
                    _hardware.SetPowerMode(mode);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Background SetPowerMode failed");
                }
            });
        }
    }

    private volatile bool _disposed;

    private void SyncMenuStates()
    {
        if (_disposed)
        {
            return;
        }
        if (_openItem is not null) _openItem.Text = _loc["TrayOpen"];
        if (_fanSubmenu is not null) _fanSubmenu.Text = _loc["TrayFanProfile"];
        if (_powerSubmenu is not null) _powerSubmenu.Text = _loc["TrayPerfProfile"];
        if (_backlightItem is not null) _backlightItem.Text = _loc["KbBacklightHeader"];
        if (_exitItem is not null) _exitItem.Text = _loc["TrayExit"];

        FanSnapshot fan = _hardware.GetFanSnapshot();
        foreach ((TrayFanOption option, RadioMenuFlyoutItem item) in _fanModeItems)
        {
            item.Text = option switch
            {
                TrayFanOption.Auto => _loc["FanAuto"],
                TrayFanOption.Max => _loc["FanMax"],
                TrayFanOption.AntiDust => _loc["FanAntiDust"],
                TrayFanOption.MaxQ => _loc["FanMaxQ"],
                TrayFanOption.Custom => _loc["FanCustom"],
                _ => item.Text
            };
            item.IsEnabled = option switch
            {
                TrayFanOption.AntiDust => fan.SupportedModes.IsAntiDustSupported,
                TrayFanOption.MaxQ => fan.SupportedModes.IsMaxQSupported,
                _ => true
            };
            item.IsChecked = option switch
            {
                TrayFanOption.Auto => fan.Mode == Fan.Mode.Auto,
                TrayFanOption.Max => fan.Mode == Fan.Mode.Max,
                TrayFanOption.MaxQ => fan.Mode == Fan.Mode.MaxQ,
                TrayFanOption.Custom => fan.Mode == Fan.Mode.Custom,
                _ => false
            };
        }

        PowerMode.Mode power = _hardware.GetPowerMode();
        foreach ((PowerMode.Mode mode, RadioMenuFlyoutItem item) in _powerModeItems)
        {
            string label = GetPowerModeLabel(mode);
            if (!string.IsNullOrEmpty(label))
            {
                item.Text = label;
            }
            item.IsChecked = power == mode;
        }

        if (_backlightItem is not null)
        {
            KeyboardSnapshot kb = _hardware.GetKeyboardSnapshot();
            _backlightItem.IsChecked = kb.LightOn;
        }
    }

    private void UpdateTooltip()
    {
        if (_disposed || _icon is null)
        {
            return;
        }

        string powerLabel = GetPowerModeLabel(_hardware.GetPowerMode());
        string modeSegment = string.IsNullOrEmpty(powerLabel) ? string.Empty : $" ({powerLabel})";
        string prefix = _hardware.IsSimulated ? $"[{_loc["TraySimMode"]}] " : string.Empty;
        string text = $"{prefix}{_loc["NavBrand"]}{modeSegment}";
        if (text.Length > ToolTipLimit)
        {
            text = text[..ToolTipLimit];
        }
        _icon.ToolTipText = text;
    }

    private string GetPowerModeLabel(PowerMode.Mode mode) => mode switch
    {
        PowerMode.Mode.Quiet => _loc["PerfQuiet"],
        PowerMode.Mode.Powersaving => _loc["PerfPowerSaver"],
        PowerMode.Mode.Performance => _loc["PerfPerformance"],
        PowerMode.Mode.Entertainment => _loc["PerfEntertainment"],
        _ => string.Empty
    };

    private void OnLanguageChanged() => _dispatcher.TryEnqueue(() =>
    {
        if (_disposed) return;
        SyncMenuStates();
        UpdateTooltip();
    });

    private void OnThemeApplied(AppThemePreference _) => _dispatcher.TryEnqueue(() =>
    {
        if (!_disposed && _menuHostRoot is not null)
        {
            _menuHostRoot.RequestedTheme = _themeService.ElementTheme;
        }
    });

    private void OnHardwareChanged(Fan.Mode _) => _dispatcher.TryEnqueue(SyncMenuStates);
    private void OnPowerChanged(PowerMode.Mode _) => _dispatcher.TryEnqueue(() =>
    {
        if (_disposed) return;
        SyncMenuStates();
        UpdateTooltip();
    });
    private void OnStateChanged() => _dispatcher.TryEnqueue(SyncMenuStates);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _pollTimer.Stop();
        _loc.Changed -= OnLanguageChanged;
        _themeService.ThemeApplied -= OnThemeApplied;
        _hardware.FanProfileChanged -= OnHardwareChanged;
        _hardware.PowerProfileChanged -= OnPowerChanged;
        _hardware.BacklightChanged -= OnStateChanged;
        _hardware.HardwareStateChanged -= OnStateChanged;
        _menu?.Hide();
        _menuHostWindow?.Close();
        _menuHostWindow = null;
        _menuHostRoot = null;
        _menuHostHwnd = 0;
        _icon?.Dispose();
        _icon = null;
        _trayIcon?.Dispose();
        _trayIcon = null;
        if (_trayIconHandle != 0)
        {
            DestroyIcon(_trayIconHandle);
            _trayIconHandle = 0;
        }
    }

    private System.Drawing.Icon? LoadCrispTrayIcon()
    {
        try
        {
            string icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "main_icon.ico");
            if (!File.Exists(icoPath))
            {
                return null;
            }

            int cx = Math.Max(16, GetSystemMetrics(49 /* SM_CXSMICON */));
            int cy = Math.Max(16, GetSystemMetrics(50 /* SM_CYSMICON */));
            if (LoadIconWithScaleDown(0, icoPath, cx, cy, out nint hIcon) == 0 && hIcon != 0)
            {
                _trayIconHandle = hIcon;
                return System.Drawing.Icon.FromHandle(hIcon);
            }

            return new System.Drawing.Icon(icoPath, new System.Drawing.Size(cx, cy));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "LoadCrispTrayIcon failed, falling back to XAML BitmapImage");
            return null;
        }
    }
}
