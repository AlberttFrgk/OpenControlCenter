using System.Runtime.InteropServices;
using OpenControlCenter.Controls;
using OpenControlCenter.Services;
using OpenControlCenter.Utility;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace OpenControlCenter.App.Services;

/// <summary>Subclasses the main window HWND to handle Clevo hotkey messages, power broadcasts, and shutdown events.</summary>
public sealed class WindowSubclassService : IDisposable
{
    private const nuint SubclassId = 0x434C564F; // "CLVO"
    private const uint WmDestroy = 0x0002;
    private const uint WmQueryEndSession = 0x0011;
    private const uint WmEndSession = 0x0016;
    private const uint WmPowerBroadcast = 0x0218;
    private const int PbtApmResumeSuspend = 0x0007;
    private const int PbtApmPowerStatusChange = 0x000A;
    private const int PbtApmResumeAutomatic = 0x0012;
    private const int MsgfltAdd = 1;
    private const int VkCapital = 0x14;
    private const int VkNumLock = 0x90;
    private const int VkScroll = 0x91;

    private delegate nint SubclassProc(nint hWnd, uint msg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilter(int message, int dwFlag);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);

    private readonly IClevoHardwareService _hardware;
    private readonly SubclassProc _proc;
    private nint _hwnd;
    private int _msgControlCenter;
    private int _msgControlCenterWmi;
    private bool _attached;

    public WindowSubclassService(IClevoHardwareService hardware)
    {
        _hardware = hardware;
        _proc = OnWindowMessage;
    }

    public void Attach(Window window)
    {
        if (_attached)
        {
            return;
        }

        _hwnd = WindowNative.GetWindowHandle(window);
        if (_hwnd == 0)
        {
            return;
        }

        if (!_hardware.IsSimulated)
        {
            _msgControlCenter = RegisterWindowMessageW("ClevoMsg_ControlCenter");
            _msgControlCenterWmi = RegisterWindowMessageW("ClevoMsg_ControlCenter_WMI");

            if (_msgControlCenter != 0)
            {
                ChangeWindowMessageFilter(_msgControlCenter, MsgfltAdd);
            }
            if (_msgControlCenterWmi != 0)
            {
                ChangeWindowMessageFilter(_msgControlCenterWmi, MsgfltAdd);
            }
        }

        _attached = SetWindowSubclass(_hwnd, _proc, SubclassId, 0);
    }

    private nint OnWindowMessage(nint hWnd, uint msg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (msg == WmDestroy)
        {
            Dispose();
            return DefSubclassProc(hWnd, msg, wParam, lParam);
        }

        if (msg == WmQueryEndSession || (msg == WmEndSession && wParam != 0))
        {
            _hardware.ShutdownHardware();
            return DefSubclassProc(hWnd, msg, wParam, lParam);
        }

        if (msg == WmPowerBroadcast)
        {
            int pbt = unchecked((int)wParam);
            if (pbt is PbtApmPowerStatusChange or PbtApmResumeSuspend or PbtApmResumeAutomatic)
            {
                bool acOnline = IsAcOnline();
                RunBackground("HandleSystemPowerBroadcast", () => _hardware.HandleSystemPowerBroadcast(acOnline));
            }
            return DefSubclassProc(hWnd, msg, wParam, lParam);
        }

        int signedMsg = unchecked((int)msg);
        if ((_msgControlCenter != 0 && signedMsg == _msgControlCenter) ||
            (_msgControlCenterWmi != 0 && signedMsg == _msgControlCenterWmi))
        {
            int cmd = unchecked((int)wParam);
            bool capsOn = (GetKeyState(VkCapital) & 0x0001) != 0;
            bool scrollOn = (GetKeyState(VkScroll) & 0x0001) != 0;
            bool numOn = (GetKeyState(VkNumLock) & 0x0001) != 0;
            RunBackground("HandleClevoHotkey", () => HandleClevoHotkey(cmd, capsOn, scrollOn, numOn));
        }

        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    private static void RunBackground(string context, Action work)
    {
        _ = Task.Run(() =>
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                AppLogger.Log("WindowSubclassService." + context, ex);
            }
        });
    }

    private void HandleClevoHotkey(int cmd, bool capsOn, bool scrollOn, bool numOn)
    {
        switch (cmd)
        {
            case 266:
                _hardware.ToggleAutoMaxFan();
                OsdOverlay.ShowFan(_hardware.GetFanSnapshot().Mode == Fan.Mode.Max);
                break;

            case 271:
            case 258:
                OsdOverlay.ShowPowerMode(_hardware.CyclePowerMode());
                break;

            case 259:
                HandleTouchpadHotkey();
                break;

            case 260:
                OsdOverlay.ShowCamera(ReadDeviceState(s => s.CameraEnabled, SystemPreferences.GetCameraState));
                SystemPreferences.NotifyHardwareStateChanged();
                break;

            case 261:
                OsdOverlay.ShowAirplane(ReadDeviceState(s => s.AirplaneModeEnabled, SystemPreferences.GetAirplaneModeState));
                SystemPreferences.NotifyHardwareStateChanged();
                break;

            case 262:
                HandleWinKeyHotkey();
                break;

            case 263:
                OsdOverlay.ShowCaps(capsOn);
                SystemPreferences.NotifyHardwareStateChanged();
                break;

            case 264:
                OsdOverlay.ShowScroll(scrollOn);
                SystemPreferences.NotifyHardwareStateChanged();
                break;

            case 265:
                OsdOverlay.ShowNum(numOn);
                SystemPreferences.NotifyHardwareStateChanged();
                break;

            case 267:
                _hardware.CheckAndSyncFanFromHardware();
                SystemPreferences.NotifyHardwareStateChanged();
                break;

            case 515:
            case 516:
            case 518:
            {
                KeyboardSnapshot kb = _hardware.GetKeyboardSnapshot();
                OsdOverlay.ShowBacklight(kb.LightOn ? kb.BrightnessStep : 0);
                break;
            }

            default:
                break;
        }
    }

    private void HandleTouchpadHotkey()
    {
        if (_hardware.IsSimulated)
        {
            bool enabled = _hardware.ToggleTouchpad();
            OsdOverlay.ShowTouchpad(enabled);
            SystemPreferences.NotifyHardwareStateChanged();
            return;
        }

        Touchpad.TryToggleFromHotkey(out _);
    }

    private void HandleWinKeyHotkey()
    {
        bool locked = !_hardware.IsSimulated && !SystemPreferences.IsRecentWinKeyChange(500)
            ? _hardware.ToggleWinKeyLock()
            : ReadDeviceState(s => s.WinKeyLocked, () => SystemPreferences.IsWinKeyLocked);

        OsdOverlay.ShowWinKeyLock(locked);
        SystemPreferences.NotifyHardwareStateChanged();
    }

    private bool ReadDeviceState(Func<SystemControlSnapshot, bool> simSelector, Func<bool> liveReader) =>
        _hardware.IsSimulated ? simSelector(_hardware.GetSystemControlSnapshot()) : liveReader();

    private static bool IsAcOnline()
    {
        if (!GetSystemPowerStatus(out SystemPowerStatus status) || status.ACLineStatus == 255)
        {
            return true;
        }
        return status.ACLineStatus == 1;
    }

    public void Dispose()
    {
        if (!_attached || _hwnd == 0)
        {
            return;
        }

        RemoveWindowSubclass(_hwnd, _proc, SubclassId);
        _attached = false;
        _hwnd = 0;
    }
}
