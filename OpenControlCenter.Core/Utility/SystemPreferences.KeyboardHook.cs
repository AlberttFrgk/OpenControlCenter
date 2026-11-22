using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OpenControlCenter.Controls;

namespace OpenControlCenter.Utility
{
    public static partial class SystemPreferences
    {
        [DllImport("PowrProf.dll", CharSet = CharSet.Auto, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool SetSuspendState(
            [MarshalAs(UnmanagedType.U1)] bool hibernate,
            [MarshalAs(UnmanagedType.U1)] bool forceCritical,
            [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);

        private const int VK_VOLUME_MUTE = 0xAD;
        private const int VK_VOLUME_DOWN = 0xAE;
        private const int VK_VOLUME_UP = 0xAF;

        private const uint WM_SYSCOMMAND = 0x0112;
        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
        private static readonly IntPtr SC_MONITORPOWER = new IntPtr(0xF170);
        private static readonly IntPtr MONITOR_OFF = new IntPtr(2);

        private const int LLKHF_ALTDOWN = 0x20;
        private const int LLKHF_INJECTED = 0x10;
        private const double ModifierFreshnessMs = 2000.0;

        private static readonly NativeMethods.LowLevelKeyboardProc _hookCallback = HookProcedure;
        private static readonly HashSet<uint> _handledFnKeys = new HashSet<uint>();
        private static readonly HashSet<uint> _handledMicKeys = new HashSet<uint>();
        private static readonly object _hookLock = new object();
        private static IntPtr _hookId = IntPtr.Zero;
        private static int _hookThreadId;
        private static bool _isWinKeyLocked = false;
        private static bool _isSwapWinFn = false;
        private static bool _isFnLock = false;
        private static long _lastWinKeyOsdTicks;
        private static long _lWinDownTicks;
        private static long _rWinDownTicks;
        private static long _lAltDownTicks;
        private static long _rAltDownTicks;
        private static int _vkF24SyncSeq;

        public static void UpdateHookState()
        {
            InstallKeyboardHook();
        }

        private static void InstallKeyboardHook()
        {
            // WH_KEYBOARD_LL callbacks are only dispatched to a thread with an active Win32 message loop.
            UiDispatcher.Post(InstallKeyboardHookCore);
        }

        private static void InstallKeyboardHookCore()
        {
            lock (_hookLock)
            {
                if (_hookId != IntPtr.Zero) return;
                try
                {
                    using (Process curProcess = Process.GetCurrentProcess())
                    using (ProcessModule curModule = curProcess.MainModule)
                    {
                        IntPtr hMod = curModule != null ? NativeMethods.GetModuleHandle(curModule.ModuleName) : IntPtr.Zero;
                        _hookId = NativeMethods.SetWindowsHookEx(
                            NativeMethods.WH_KEYBOARD_LL,
                            _hookCallback,
                            hMod,
                            0);
                        if (_hookId == IntPtr.Zero && hMod != IntPtr.Zero)
                        {
                            _hookId = NativeMethods.SetWindowsHookEx(
                                NativeMethods.WH_KEYBOARD_LL,
                                _hookCallback,
                                IntPtr.Zero,
                                0);
                        }
                        if (_hookId != IntPtr.Zero)
                        {
                            _hookThreadId = Environment.CurrentManagedThreadId;
                            _handledFnKeys.Clear();
                            _handledMicKeys.Clear();
                            ResetModifierTracking();
                        }
                        else
                        {
                            int err = Marshal.GetLastWin32Error();
                            AppLogger.Log("SystemPreferences.InstallKeyboardHook", new System.ComponentModel.Win32Exception(err));
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Log("SystemPreferences.InstallKeyboardHook", ex);
                }
            }
        }

        private static void RemoveKeyboardHook()
        {
            int ownerThreadId;
            lock (_hookLock)
            {
                if (_hookId == IntPtr.Zero) return;
                ownerThreadId = _hookThreadId;
            }

            if (ownerThreadId == 0 || Environment.CurrentManagedThreadId == ownerThreadId || UiDispatcher.PostHandler == null)
            {
                RemoveKeyboardHookCore();
            }
            else
            {
                UiDispatcher.Post(RemoveKeyboardHookCore);
            }
        }

        private static void RemoveKeyboardHookCore()
        {
            lock (_hookLock)
            {
                if (_hookId != IntPtr.Zero)
                {
                    try
                    {
                        NativeMethods.UnhookWindowsHookEx(_hookId);
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Log("SystemPreferences.RemoveKeyboardHook", ex);
                    }
                    _hookId = IntPtr.Zero;
                    _hookThreadId = 0;
                    _handledFnKeys.Clear();
                    _handledMicKeys.Clear();
                    ResetModifierTracking();
                }
            }
        }

        private static IntPtr HookProcedure(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0)
            {
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            var hookStruct = (NativeMethods.KbdllHookStruct)Marshal.PtrToStructure(lParam, typeof(NativeMethods.KbdllHookStruct));
            int msg = (int)wParam;
            bool isKeyDown = msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN;
            bool isKeyUp = msg == NativeMethods.WM_KEYUP || msg == NativeMethods.WM_SYSKEYUP;
            uint vk = hookStruct.vkCode;

            UpdateModifierTracking(vk, isKeyDown, isKeyUp);

            // Handle mic-mute hotkeys before LLKHF_INJECTED filtering because HID/ACPI filter drivers may inject
            // VK_F20 or Win+Alt+K, and this hook never synthesizes either sequence.
            if (TryHandleMicrophoneMuteHotkey(vk, hookStruct.flags, isKeyDown, isKeyUp))
            {
                return (IntPtr)1;
            }

            // Track hardware/HID-driver Ctrl+Win+F24 before LLKHF_INJECTED filtering because Precision Touchpad HID
            // drivers often inject VK_F24; skip only our own tagged synthetic shortcut.
            TryTrackExternalTouchpadShortcut(vk, hookStruct.flags, hookStruct.dwExtraInfo, isKeyDown, isKeyUp);

            // Ignore other synthetic keys to prevent hook recursion and self-blocking
            if ((hookStruct.flags & LLKHF_INJECTED) != 0)
            {
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            if (ShouldSwallowWinKeyLock(vk, isKeyDown))
            {
                return (IntPtr)1;
            }

            if (OsdOverlay.IsEnabled && isKeyUp)
            {
                DispatchKeyUpOsd(vk);
            }

            if (TrySwallowFnLockHotkey(vk, isKeyDown, isKeyUp, hookStruct.flags))
            {
                return (IntPtr)1;
            }

            return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private static bool ShouldSwallowWinKeyLock(uint vk, bool isKeyDown)
        {
            if (!_isWinKeyLocked || (vk != NativeMethods.VK_LWIN && vk != NativeMethods.VK_RWIN))
            {
                return false;
            }

            if (isKeyDown && OsdOverlay.IsEnabled && MonotonicClock.ElapsedMs(_lastWinKeyOsdTicks) >= 500.0)
            {
                _lastWinKeyOsdTicks = MonotonicClock.NowTicks();
                OsdOverlay.ShowWinKeyLock(true);
            }
            return true;
        }

        private static void DispatchKeyUpOsd(uint vk)
        {
            switch (vk)
            {
                case NativeMethods.VK_CAPITAL:
                    OsdOverlay.ShowCaps(GetCapsLockState());
                    break;
                case NativeMethods.VK_NUMLOCK:
                    OsdOverlay.ShowNum(GetNumLockState());
                    break;
                case NativeMethods.VK_SCROLL:
                    OsdOverlay.ShowScroll(GetScrollLockState());
                    break;
                case VK_AIRPLANE:
                    Task.Delay(120).ContinueWith(_ =>
                    {
                        bool airState = GetAirplaneModeState();
                        _lastAirplaneState = airState;
                        _suppressAirplaneOsdUntilTicks = MonotonicClock.DeadlineFromNowMs(2000.0);
                        OsdOverlay.ShowAirplane(airState);
                    });
                    break;
            }
        }

        private static void TryTrackExternalTouchpadShortcut(uint vk, uint flags, IntPtr extraInfo, bool isKeyDown, bool isKeyUp)
        {
            if (vk != NativeMethods.VK_F24)
            {
                return;
            }

            bool isOwnSynthetic = extraInfo == Touchpad.SyntheticKeyExtraInfo
                || ((flags & LLKHF_INJECTED) != 0 && Touchpad.IsSyntheticShortcutInFlight);
            if (isOwnSynthetic)
            {
                return;
            }

            if (isKeyDown)
            {
                Touchpad.RecordHardwareShortcutKeyDown();
                return;
            }

            if (isKeyUp)
            {
                Touchpad.RecordHardwareShortcutKeyUp();
                int seq = Interlocked.Increment(ref _vkF24SyncSeq);
                QueueHookAction("TouchpadVkF24Sync", () =>
                {
                    bool state = Touchpad.WaitAndSyncFromPrecisionTouchpad();
                    if (Volatile.Read(ref _vkF24SyncSeq) == seq)
                    {
                        OsdOverlay.ShowTouchpad(state);
                    }
                });
            }
        }

        private static bool TrySwallowFnLockHotkey(uint vk, bool isKeyDown, bool isKeyUp, uint hookFlags)
        {
            if (!_isFnLock || _lastEcKeyboardState[0] != 0 || !IsFnKey(vk) || HasActiveModifierKeys(hookFlags))
            {
                return false;
            }

            if (isKeyDown && HandleFnAction(vk))
            {
                _handledFnKeys.Add(vk);
                return true;
            }

            return isKeyUp && _handledFnKeys.Remove(vk);
        }

        private static bool TryHandleMicrophoneMuteHotkey(uint vk, uint hookFlags, bool isKeyDown, bool isKeyUp)
        {
            if (isKeyUp && _handledMicKeys.Remove(vk))
            {
                return true;
            }

            bool isMicKey = vk == NativeMethods.VK_F20
                || (vk == NativeMethods.VK_K && IsWinKeyActive() && IsAltKeyActive(hookFlags));
            if (!isMicKey || IsKeyDownAsync(NativeMethods.VK_CONTROL) || IsKeyDownAsync(NativeMethods.VK_SHIFT))
            {
                return false;
            }

            if (isKeyDown)
            {
                if (_handledMicKeys.Add(vk))
                {
                    QueueHookAction("ToggleMicrophone", () => ToggleMicrophone());
                }
                return true;
            }

            return _handledMicKeys.Contains(vk);
        }

        private static void UpdateModifierTracking(uint vk, bool isKeyDown, bool isKeyUp)
        {
            if (!isKeyDown && !isKeyUp)
            {
                return;
            }

            long value = isKeyDown ? MonotonicClock.NowTicks() : 0;
            switch (vk)
            {
                case NativeMethods.VK_LWIN:
                    _lWinDownTicks = value;
                    break;
                case NativeMethods.VK_RWIN:
                    _rWinDownTicks = value;
                    break;
                case NativeMethods.VK_LMENU:
                case NativeMethods.VK_MENU:
                    _lAltDownTicks = value;
                    break;
                case NativeMethods.VK_RMENU:
                    _rAltDownTicks = value;
                    break;
            }
        }

        private static void ResetModifierTracking()
        {
            _lWinDownTicks = 0;
            _rWinDownTicks = 0;
            _lAltDownTicks = 0;
            _rAltDownTicks = 0;
        }

        private static bool IsKeyDownAsync(int vk) => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;

        private static bool IsTrackedModifierFresh(long downTicks) =>
            downTicks != 0 && MonotonicClock.ElapsedMs(downTicks) < ModifierFreshnessMs;

        private static bool IsWinKeyActive() =>
            IsKeyDownAsync(NativeMethods.VK_LWIN) || IsKeyDownAsync(NativeMethods.VK_RWIN)
            || IsTrackedModifierFresh(_lWinDownTicks) || IsTrackedModifierFresh(_rWinDownTicks);

        private static bool IsAltKeyActive(uint hookFlags) =>
            (hookFlags & LLKHF_ALTDOWN) != 0 || IsKeyDownAsync(NativeMethods.VK_MENU)
            || IsTrackedModifierFresh(_lAltDownTicks) || IsTrackedModifierFresh(_rAltDownTicks);

        private static bool HasActiveModifierKeys(uint hookFlags)
        {
            // Allow OS shortcuts (Alt+F4, Ctrl+F5, Shift+F10, Win+F1) through normally
            return IsKeyDownAsync(NativeMethods.VK_CONTROL)
                || IsKeyDownAsync(NativeMethods.VK_SHIFT)
                || IsAltKeyActive(hookFlags)
                || IsWinKeyActive();
        }

        private static void QueueHookAction(string name, Action action)
        {
            Task.Run(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    AppLogger.Log("SystemPreferences.KeyboardHook." + name, ex);
                }
            });
        }

        private static bool IsFnKey(uint vk) => vk >= 0x70 && vk <= 0x7B;

        private static bool HandleFnAction(uint vk)
        {
            switch (vk)
            {
                case 0x70:
                    QueueHookAction("Touchpad", () => Touchpad.ToggleTouchpad());
                    return true;
                case 0x71:
                    NativeMethods.PostMessage(HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, MONITOR_OFF);
                    return true;
                case 0x72:
                    NativeMethods.keybd_event(VK_VOLUME_MUTE, 0, 0, 0);
                    NativeMethods.keybd_event(VK_VOLUME_MUTE, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
                    return true;
                case 0x73:
                    QueueHookAction("CycleBacklight", CycleKeyboardBacklight);
                    return true;
                case 0x74:
                    NativeMethods.keybd_event(VK_VOLUME_DOWN, 0, 0, 0);
                    NativeMethods.keybd_event(VK_VOLUME_DOWN, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
                    return true;
                case 0x75:
                    NativeMethods.keybd_event(VK_VOLUME_UP, 0, 0, 0);
                    NativeMethods.keybd_event(VK_VOLUME_UP, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
                    return true;
                case 0x76:
                    NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, 0, 0);
                    NativeMethods.keybd_event(0x50, 0, 0, 0);
                    NativeMethods.keybd_event(0x50, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
                    NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
                    return true;
                case 0x77:
                    QueueHookAction("BrightnessDown", () => AdjustScreenBrightness(-10));
                    return true;
                case 0x78:
                    QueueHookAction("BrightnessUp", () => AdjustScreenBrightness(10));
                    return true;
                case 0x79:
                    QueueHookAction("ToggleCamera", () => ToggleCamera());
                    return true;
                case 0x7A:
                    QueueHookAction("ToggleAirplane", () => ToggleAirplaneMode());
                    return true;
                case 0x7B:
                    QueueHookAction("Suspend", () => SetSuspendState(false, false, false));
                    return true;
            }
            return false;
        }
    }
}

