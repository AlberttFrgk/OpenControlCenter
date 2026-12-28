using System.Collections.ObjectModel;
using OpenControlCenter.App.Helpers;
using OpenControlCenter.App.Services;
using OpenControlCenter.App.Startup;
using OpenControlCenter.Controls;
using OpenControlCenter.Services;
using OpenControlCenter.Utility;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace OpenControlCenter.App.ViewModels;

public sealed record ShellNotice(
    string Key,
    string Title,
    string Message,
    InfoBarSeverity Severity,
    bool CanNavigateToSettings = false,
    string ActionText = "");

public sealed partial class ShellViewModel : ObservableObject, IDisposable
{
    private readonly IClevoHardwareService _hardware;
    private readonly LocService _loc;
    private readonly LaunchOptions _options;
    private readonly DispatcherQueue _dispatcher;
    private readonly VisibilityPollTimer _batteryIconTimer;
    private readonly Action _onLocChanged;
    private readonly Action<bool> _onPowerLineChanged;
    private readonly Action _onHardwareStateChanged;
    private bool _disposed;

    public ShellViewModel(
        IClevoHardwareService hardware,
        LocService loc,
        LaunchOptions options,
        DispatcherQueue dispatcher)
    {
        _hardware = hardware;
        _loc = loc;
        _options = options;
        _dispatcher = dispatcher;
        _onLocChanged = () => _dispatcher.TryEnqueue(RebuildNotices);
        _onPowerLineChanged = _ => _dispatcher.TryEnqueue(UpdateBatteryNavGlyph);
        _onHardwareStateChanged = () => _dispatcher.TryEnqueue(UpdateBatteryNavGlyph);
        _loc.Changed += _onLocChanged;
        _hardware.PowerLineChanged += _onPowerLineChanged;
        _hardware.HardwareStateChanged += _onHardwareStateChanged;

        _batteryIconTimer = new VisibilityPollTimer(_dispatcher, TimeSpan.FromSeconds(5), UpdateBatteryNavGlyph);
        UpdateBatteryNavGlyph();

        LaptopModel = HardwareDetector.DetectLaptopModel();
        HasLaptopModel = !string.IsNullOrWhiteSpace(LaptopModel);
    }

    public ObservableCollection<ShellNotice> Notices { get; } = new();

    [ObservableProperty]
    public partial string LaptopModel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasLaptopModel { get; set; }

    [ObservableProperty]
    public partial bool IsStarting { get; set; } = true;

    [ObservableProperty]
    public partial bool IsReady { get; set; }

    [ObservableProperty]
    public partial string? StartupError { get; set; }

    [ObservableProperty]
    public partial string BatteryNavGlyph { get; set; } = "\uEBAA";

    public async Task InitializeAsync()
    {
        try
        {
            await Task.Run(() => _hardware.InitializeHardware(!_options.Simulate));
            RebuildNotices();
            UpdateBatteryNavGlyph();
            _batteryIconTimer.Attach();
            IsReady = true;
            IsStarting = false;
        }
        catch (Exception ex)
        {
            AppLogger.Log("ShellViewModel.InitializeAsync", ex);
            StartupError = ex.Message;
            IsStarting = false;
            Notices.Add(new ShellNotice(
                "startup-error",
                _loc["CommonNotice"],
                ex.Message,
                InfoBarSeverity.Error,
                CanNavigateToSettings: true,
                ActionText: _loc["NavSettings"]));
            IsReady = true;
        }
    }

    public void RebuildNotices()
    {
        Notices.Clear();

        if (!string.IsNullOrEmpty(StartupError))
        {
            Notices.Add(new ShellNotice(
                "startup-error",
                _loc["CommonNotice"],
                StartupError,
                InfoBarSeverity.Error,
                CanNavigateToSettings: true,
                ActionText: _loc["NavSettings"]));
        }

        if (_hardware.IsSimulated)
        {
            if (!_options.CleanSimulate)
            {
                Notices.Add(new ShellNotice(
                    "simulated",
                    _loc["TraySimMode"],
                    _loc["DashboardSimulatedNotice"],
                    InfoBarSeverity.Informational));
            }
            return;
        }

        if (!_hardware.IsDriverWorking())
        {
            Notices.Add(new ShellNotice(
                "driver-missing",
                _loc["DriverStatusMissing"],
                _loc["DashboardFailsafeActive"],
                InfoBarSeverity.Warning,
                CanNavigateToSettings: true,
                ActionText: _loc["NavSettings"]));
        }

        if (!Program.IsAdministrator())
        {
            Notices.Add(new ShellNotice(
                "not-admin",
                _loc["CommonNotice"],
                _loc["ShellNotAdminMsg"],
                InfoBarSeverity.Warning));
        }
    }

    [RelayCommand]
    private void DismissNotice(ShellNotice? notice)
    {
        if (notice is not null)
        {
            Notices.Remove(notice);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _batteryIconTimer.Dispose();
        _loc.Changed -= _onLocChanged;
        _hardware.PowerLineChanged -= _onPowerLineChanged;
        _hardware.HardwareStateChanged -= _onHardwareStateChanged;
    }

    private void UpdateBatteryNavGlyph()
    {
        if (_hardware.IsSimulated)
        {
            SystemControlSnapshot snap = _hardware.GetSystemControlSnapshot();
            bool smart = snap.BatteryTelemetry.PowerOnline && snap.BatteryCharge.Enabled;
            BatteryNavGlyph = BatteryControl.ResolveBatteryIconGlyph(snap.BatteryPercent, snap.BatteryTelemetry.IsCharging, smart);
            return;
        }

        if (NativeMethods.GetSystemPowerStatus(out NativeMethods.SystemPowerStatus status) &&
            status.BatteryLifePercent <= 100)
        {
            bool charging = (status.BatteryFlag & 8) != 0;
            bool powerOnline = status.ACLineStatus == 1;
            bool smart = powerOnline && BatteryControl.IsSmartChargeEnabled();
            BatteryNavGlyph = BatteryControl.ResolveBatteryIconGlyph(status.BatteryLifePercent, charging, smart);
        }
    }
}
