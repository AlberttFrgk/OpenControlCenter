using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using OpenControlCenter.Utility;

namespace OpenControlCenter.Controls
{
    internal readonly record struct TouchpadStartupPlan(bool ShouldSyncEc, bool ShouldDispatchShortcut, bool TargetState);

    public static class Touchpad
    {
        private const string PrecisionTouchpadStatusKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status";
        private const string AppRegistryKey = @"HKEY_CURRENT_USER\Software\OpenControlCenter";
        private const string TouchpadEnabledValueName = "TouchpadEnabled";
        private const int SyntheticKeyTag = 0x4F434354; // "OCCT"

        internal static readonly IntPtr SyntheticKeyExtraInfo = new IntPtr(SyntheticKeyTag);

        private static readonly TouchpadTransitionTracker _tracker = new TouchpadTransitionTracker(MonotonicClock.NowMs);
        private static readonly object _touchpadToggleLock = new object();
        private static volatile bool _syntheticShortcutInFlight;
        private static volatile bool _startupRestoreActive;
        private static int _startupVerifyId;
        private static int _userMutationSeq;

        public static event Action<bool> TouchpadStateChanged;

        internal static bool IsSyntheticShortcutInFlight => _syntheticShortcutInFlight;

        public static bool IsHardwareEventSuppressed
        {
            get
            {
                lock (_touchpadToggleLock)
                {
                    return _tracker.IsInToggleEchoWindow();
                }
            }
        }

        internal static TouchpadStartupPlan ComputeStartupRestorePlan(bool? savedEnabled, bool? windowsPtpEnabled, bool? ecEnabled)
        {
            if (savedEnabled.HasValue)
            {
                bool target = savedEnabled.Value;
                bool shouldDispatchShortcut = windowsPtpEnabled.HasValue && windowsPtpEnabled.Value != target;
                return new TouchpadStartupPlan(ShouldSyncEc: true, shouldDispatchShortcut, target);
            }

            bool fallback = windowsPtpEnabled ?? ecEnabled ?? true;
            return new TouchpadStartupPlan(ShouldSyncEc: true, ShouldDispatchShortcut: false, fallback);
        }

        public static void Initialize() => RestoreSavedState();

        internal static void RestoreSavedState()
        {
            try
            {
                bool? savedEnabled = ReadSavedTouchpadPreference();
                bool? windowsPtpEnabled = GetWindowsPrecisionTouchpadState();
                bool? ecEnabled = savedEnabled.HasValue ? null : ReadEcTouchpadState();
                TouchpadStartupPlan plan = ComputeStartupRestorePlan(savedEnabled, windowsPtpEnabled, ecEnabled);

                int expectedSeq;
                lock (_touchpadToggleLock)
                {
                    expectedSeq = Volatile.Read(ref _userMutationSeq);
                    if (plan.ShouldSyncEc)
                    {
                        SyncDchuAndRegistry(plan.TargetState);
                    }
                    _tracker.RecordExplicitSet(plan.TargetState, plan.ShouldDispatchShortcut);
                    SystemPreferences.RecordTouchpadState(plan.TargetState);
                    if (plan.ShouldDispatchShortcut)
                    {
                        DispatchPrecisionTouchpadShortcut();
                    }
                }

                if (savedEnabled.HasValue)
                {
                    ScheduleStartupRestoreVerification(plan.TargetState, expectedSeq);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("Touchpad.RestoreSavedState", ex);
            }
        }

        private static void ScheduleStartupRestoreVerification(bool target, int expectedSeq)
        {
            int verifyId = Interlocked.Increment(ref _startupVerifyId);
            _startupRestoreActive = true;
            _ = VerifyStartupTouchpadStateAsync(target, expectedSeq, verifyId);
        }

        private static async Task VerifyStartupTouchpadStateAsync(bool target, int expectedSeq, int verifyId)
        {
            try
            {
                int[] delaysMs = { 1200, 1800, 3000 };
                foreach (int delayMs in delaysMs)
                {
                    await Task.Delay(delayMs).ConfigureAwait(false);
                    if (Volatile.Read(ref _userMutationSeq) != expectedSeq ||
                        Volatile.Read(ref _startupVerifyId) != verifyId)
                    {
                        return;
                    }

                    if (TryVerifyOrReapplyTouchpad(target, expectedSeq))
                    {
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("Touchpad.VerifyStartupTouchpadState", ex);
            }
            finally
            {
                if (Volatile.Read(ref _startupVerifyId) == verifyId)
                {
                    _startupRestoreActive = false;
                }
            }
        }

        private static bool TryVerifyOrReapplyTouchpad(bool target, int expectedSeq)
        {
            lock (_touchpadToggleLock)
            {
                if (Volatile.Read(ref _userMutationSeq) != expectedSeq)
                {
                    return true;
                }

                bool? ptp = GetWindowsPrecisionTouchpadState();
                bool? ec = ReadEcTouchpadState();
                bool ptpMatches = !ptp.HasValue || ptp.Value == target;
                bool ecMatches = !ec.HasValue || ec.Value == target;
                if (ptpMatches && ecMatches)
                {
                    return true;
                }

                if (!ptpMatches && NativeMethods.GetForegroundWindow() != IntPtr.Zero)
                {
                    _tracker.RecordExplicitSet(target, shortcutDispatched: true);
                    DispatchPrecisionTouchpadShortcut();
                    SyncDchuAndRegistry(target);
                }
                else if (!ecMatches)
                {
                    SyncDchuAndRegistry(target);
                }

                SystemPreferences.RecordTouchpadState(target);
                return false;
            }
        }

        public static void SyncTouchpadToEC(bool enable)
        {
            try
            {
                byte[] state = new byte[4] { (byte)(enable ? 1 : 0), 0, 0, 0 };
                InsydeDriver.WriteAppSettings(1, 10, 1, ref state[0]);
            }
            catch (Exception ex)
            {
                AppLogger.Log("Touchpad.SyncTouchpadToEC", ex);
            }
        }

        private static bool? GetWindowsPrecisionTouchpadState()
        {
            try
            {
                object ptpVal = Registry.GetValue(PrecisionTouchpadStatusKey, "Enabled", null);
                if (ptpVal != null)
                {
                    return Convert.ToInt32(ptpVal) != 0;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("Touchpad.GetWindowsPrecisionTouchpadState", ex);
            }
            return null;
        }

        private static bool? ReadSavedTouchpadPreference()
        {
            try
            {
                object appVal = Registry.GetValue(AppRegistryKey, TouchpadEnabledValueName, null);
                return appVal != null ? Convert.ToInt32(appVal) != 0 : null;
            }
            catch (Exception ex)
            {
                AppLogger.Log("Touchpad.ReadSavedTouchpadPreference", ex);
                return null;
            }
        }

        private static bool? ReadEcTouchpadState()
        {
            try
            {
                int ecState = 0;
                int ret = InsydeDriver.GetDCHU_Data_Integer(9, ref ecState);
                return ret >= 0 ? ecState == 1 : null;
            }
            catch (Exception ex)
            {
                AppLogger.Log("Touchpad.ReadEcTouchpadState", ex);
                return null;
            }
        }

        private static bool? ReadRawTouchpadState() =>
            GetWindowsPrecisionTouchpadState() ?? ReadEcTouchpadState();

        private static bool ReadAppSavedTouchpadState() =>
            ReadSavedTouchpadPreference() ?? true;

        public static bool GetTouchpadState()
        {
            try
            {
                bool? rawState = ReadRawTouchpadState();
                lock (_touchpadToggleLock)
                {
                    return _tracker.ResolveState(rawState, ReadAppSavedTouchpadState);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("Touchpad.GetTouchpadState", ex);
            }
            return true;
        }

        private static bool GetTouchpadStateCoreLocked()
        {
            try
            {
                bool? rawState = ReadRawTouchpadState();
                return _tracker.ResolveState(rawState, ReadAppSavedTouchpadState);
            }
            catch (Exception ex)
            {
                AppLogger.Log("Touchpad.GetTouchpadState", ex);
            }
            return true;
        }

        internal static void RecordHardwareShortcutKeyDown()
        {
            bool? previousPtpState = GetWindowsPrecisionTouchpadState();
            lock (_touchpadToggleLock)
            {
                Interlocked.Increment(ref _userMutationSeq);
                _tracker.RecordHardwareShortcutKeyDown(previousPtpState);
            }
        }

        internal static void RecordHardwareShortcutKeyUp()
        {
            lock (_touchpadToggleLock)
            {
                _tracker.RecordHardwareShortcutKeyUp();
            }
        }

        internal static bool WaitAndSyncFromPrecisionTouchpad(int maxWaitMs = 180)
        {
            bool? preState;
            lock (_touchpadToggleLock)
            {
                preState = _tracker.ConsumePreShortcutPtpState();
            }

            if (preState.HasValue && maxWaitMs > 0)
            {
                int waitedMs = 0;
                while (waitedMs < maxWaitMs)
                {
                    bool? currentPtp = GetWindowsPrecisionTouchpadState();
                    if (currentPtp.HasValue && currentPtp.Value != preState.Value)
                    {
                        break;
                    }
                    Thread.Sleep(20);
                    waitedMs += 20;
                }
            }

            return SyncFromPrecisionTouchpad();
        }

        internal static void NotifyExternalState(bool enable)
        {
            lock (_touchpadToggleLock)
            {
                if (_startupRestoreActive || _tracker.HasActivePendingDesired())
                {
                    return;
                }

                Interlocked.Increment(ref _userMutationSeq);
                _tracker.RecordExternalSync(enable);
                SyncDchuAndRegistry(enable);
                SystemPreferences.RecordTouchpadState(enable);
            }

            TouchpadStateChanged?.Invoke(enable);
        }

        private static NativeMethods.Input CreateKeyboardInput(byte vk, uint flags)
        {
            return new NativeMethods.Input
            {
                type = NativeMethods.INPUT_KEYBOARD,
                u = new NativeMethods.InputUnion
                {
                    ki = new NativeMethods.KeybdInput
                    {
                        wVk = vk,
                        wScan = 0,
                        dwFlags = flags,
                        time = 0,
                        dwExtraInfo = SyntheticKeyExtraInfo
                    }
                }
            };
        }

        private static void DispatchPrecisionTouchpadShortcut()
        {
            _syntheticShortcutInFlight = true;
            try
            {
                NativeMethods.Input[] inputs = new NativeMethods.Input[]
                {
                    CreateKeyboardInput(NativeMethods.VK_CONTROL, 0),
                    CreateKeyboardInput(NativeMethods.VK_LWIN, NativeMethods.KEYEVENTF_EXTENDEDKEY),
                    CreateKeyboardInput(NativeMethods.VK_F24, 0),
                    CreateKeyboardInput(NativeMethods.VK_F24, NativeMethods.KEYEVENTF_KEYUP),
                    CreateKeyboardInput(NativeMethods.VK_LWIN, NativeMethods.KEYEVENTF_KEYUP | NativeMethods.KEYEVENTF_EXTENDEDKEY),
                    CreateKeyboardInput(NativeMethods.VK_CONTROL, NativeMethods.KEYEVENTF_KEYUP)
                };

                uint sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(NativeMethods.Input)));
                if (sent == 0)
                {
                    NativeMethods.keybd_event(NativeMethods.VK_CONTROL, 0, 0, SyntheticKeyTag);
                    NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_EXTENDEDKEY, SyntheticKeyTag);
                    NativeMethods.keybd_event(NativeMethods.VK_F24, 0, 0, SyntheticKeyTag);
                    NativeMethods.keybd_event(NativeMethods.VK_F24, 0, NativeMethods.KEYEVENTF_KEYUP, SyntheticKeyTag);
                    NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_KEYUP | NativeMethods.KEYEVENTF_EXTENDEDKEY, SyntheticKeyTag);
                    NativeMethods.keybd_event(NativeMethods.VK_CONTROL, 0, NativeMethods.KEYEVENTF_KEYUP, SyntheticKeyTag);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("Touchpad.DispatchPrecisionTouchpadShortcut", ex);
            }
            finally
            {
                _syntheticShortcutInFlight = false;
            }
        }

        public static bool SyncFromPrecisionTouchpad()
        {
            bool state = GetWindowsPrecisionTouchpadState() ?? GetTouchpadState();
            lock (_touchpadToggleLock)
            {
                Interlocked.Increment(ref _userMutationSeq);
                _tracker.RecordExternalSync(state);
                SyncTouchpadToEC(state);
                PersistTouchpadState(state);
                SystemPreferences.RecordTouchpadState(state);
            }

            TouchpadStateChanged?.Invoke(state);
            SystemPreferences.NotifyHardwareStateChanged();
            return state;
        }

        private static void PersistTouchpadState(bool enable)
        {
            try
            {
                Registry.SetValue(AppRegistryKey, TouchpadEnabledValueName, enable ? 1 : 0, RegistryValueKind.DWord);
            }
            catch (Exception ex)
            {
                AppLogger.Log("Touchpad.PersistTouchpadState", ex);
            }
        }

        private static void SyncDchuAndRegistry(bool enable)
        {
            SyncTouchpadToEC(enable);

            try
            {
                byte[] buffer = BitConverter.GetBytes(enable ? 1u : 0u);
                InsydeDriver.SetDCHU_Data(42, buffer, 4);
            }
            catch (Exception ex)
            {
                AppLogger.Log("Touchpad.SyncDchuAndRegistry", ex);
            }

            PersistTouchpadState(enable);
        }

        private static void ApplyExplicitStateLocked(bool enable)
        {
            Interlocked.Increment(ref _userMutationSeq);
            bool current = GetTouchpadStateCoreLocked();
            bool shortcutDispatched = current != enable;
            _tracker.RecordExplicitSet(enable, shortcutDispatched);
            if (shortcutDispatched)
            {
                DispatchPrecisionTouchpadShortcut();
            }

            SyncDchuAndRegistry(enable);
            SystemPreferences.RecordTouchpadState(enable);
        }

        private static void PublishTouchpadState(bool enable, bool showOsd)
        {
            if (showOsd)
            {
                OsdOverlay.ShowTouchpad(enable);
            }
            TouchpadStateChanged?.Invoke(enable);
            SystemPreferences.NotifyHardwareStateChanged();
        }

        public static bool SetTouchpadState(bool enable, bool showOsd = true)
        {
            lock (_touchpadToggleLock)
            {
                ApplyExplicitStateLocked(enable);
            }

            PublishTouchpadState(enable, showOsd);
            return enable;
        }

        public static void HandleHardwareStateChange(bool enable)
        {
            lock (_touchpadToggleLock)
            {
                bool? ptpState = GetWindowsPrecisionTouchpadState();
                HardwareTouchpadAction action = _tracker.EvaluateHardwareStateChange(enable, ptpState);
                if (action == HardwareTouchpadAction.IgnoreSameStateEcho)
                {
                    return;
                }

                Interlocked.Increment(ref _userMutationSeq);
                if (action == HardwareTouchpadAction.ApplyWithShortcut)
                {
                    DispatchPrecisionTouchpadShortcut();
                }

                SyncDchuAndRegistry(enable);
                SystemPreferences.RecordTouchpadState(enable);
            }

            PublishTouchpadState(enable, showOsd: true);
        }

        internal static bool TryToggleFromHotkey(out bool enabled)
        {
            bool nextState;
            lock (_touchpadToggleLock)
            {
                if (!_tracker.CanToggleFromHotkey())
                {
                    enabled = GetTouchpadStateCoreLocked();
                    return false;
                }

                nextState = !GetTouchpadStateCoreLocked();
                ApplyExplicitStateLocked(nextState);
            }

            PublishTouchpadState(nextState, showOsd: true);
            enabled = nextState;
            return true;
        }

        public static bool ToggleTouchpad()
        {
            TryToggleFromHotkey(out bool enabled);
            return enabled;
        }
    }
}
