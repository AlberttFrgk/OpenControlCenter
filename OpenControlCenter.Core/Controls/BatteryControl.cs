using System;
using System.Management;
using OpenControlCenter.Utility;

namespace OpenControlCenter.Controls
{
    public enum BatteryChargeMode
    {
        Maximum,      // Constantly charge to 100% (FlexiCharger disabled)
        Recommended,  // Charge under 70%, stop at 80%
        Custom        // Custom user-defined start and stop thresholds
    }

    public struct BatteryChargeStatus
    {
        public bool Enabled { get; set; }
        public int StartThreshold { get; set; }
        public int StopThreshold { get; set; }
        public BatteryChargeMode Mode { get; set; }
    }

    public struct BatteryTelemetry
    {
        public int VoltageMv { get; set; }
        public int ChargeRateMw { get; set; }
        public int DischargeRateMw { get; set; }
        public bool IsCharging { get; set; }
        public bool IsDischarging { get; set; }
        public bool PowerOnline { get; set; }
    }

    public static class BatteryControl
    {
        private const string AppRegistryKey = @"HKEY_CURRENT_USER\Software\OpenControlCenter";
        private static bool? _lastKnownSmartCharge;
        private static long _lastHardwareResyncTicks;

        private static int GetDCHU_Data_Integer(int command, ref int data)
        {
            return InsydeDriver.GetDCHU_Data_Integer(command, ref data);
        }

        private static void SetDCHU_Data(int command, byte[] buffer, int length)
        {
            InsydeDriver.SetDCHU_Data(command, buffer, length);
        }

        public static BatteryTelemetry GetTelemetry()
        {
            var telemetry = new BatteryTelemetry();
            TryPopulateWmiBatteryStatus(ref telemetry);

            if (telemetry.VoltageMv <= 0)
            {
                TryPopulateWin32DesignVoltage(ref telemetry);
            }

            return telemetry;
        }

        private static void TryPopulateWmiBatteryStatus(ref BatteryTelemetry telemetry)
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT Voltage, ChargeRate, DischargeRate, Charging, Discharging, PowerOnline FROM BatteryStatus"))
                {
                    bool populated = false;
                    foreach (ManagementBaseObject obj in searcher.Get())
                    {
                        if (!populated)
                        {
                            PopulateFromWmiBatteryObject(obj, ref telemetry);
                            populated = true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("BatteryControl.GetTelemetry.Wmi", ex);
            }
        }

        private static void PopulateFromWmiBatteryObject(ManagementBaseObject obj, ref BatteryTelemetry telemetry)
        {
            if (obj["Voltage"] != null) telemetry.VoltageMv = Convert.ToInt32(obj["Voltage"]);
            if (obj["ChargeRate"] != null) telemetry.ChargeRateMw = Convert.ToInt32(obj["ChargeRate"]);
            if (obj["DischargeRate"] != null) telemetry.DischargeRateMw = Convert.ToInt32(obj["DischargeRate"]);
            if (obj["Charging"] != null) telemetry.IsCharging = Convert.ToBoolean(obj["Charging"]);
            if (obj["Discharging"] != null) telemetry.IsDischarging = Convert.ToBoolean(obj["Discharging"]);
            if (obj["PowerOnline"] != null) telemetry.PowerOnline = Convert.ToBoolean(obj["PowerOnline"]);
        }

        private static void TryPopulateWin32DesignVoltage(ref BatteryTelemetry telemetry)
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT DesignVoltage FROM Win32_Battery"))
                {
                    foreach (ManagementBaseObject obj in searcher.Get())
                    {
                        if (telemetry.VoltageMv <= 0 && obj["DesignVoltage"] != null)
                        {
                            telemetry.VoltageMv = Convert.ToInt32(obj["DesignVoltage"]);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("BatteryControl.GetTelemetry.Win32", ex);
            }
        }

        internal static BatteryChargeStatus ResolveEffectiveChargeStatus(
            int? savedModeRaw,
            int? savedStartRaw,
            int? savedStopRaw,
            bool hwReadSucceeded,
            int hwRawData,
            out bool needsHardwareResync)
        {
            bool hwEnabled = false;
            int hwStart = 90;
            int hwStop = 100;
            BatteryChargeMode hwMode = BatteryChargeMode.Maximum;

            bool hasValidHw = hwReadSucceeded;
            if (hasValidHw)
            {
                hwEnabled = (hwRawData & 0xFF) != 0;
                hwStart = (hwRawData >> 8) & 0xFF;
                hwStop = (hwRawData >> 16) & 0xFF;

                if (hwStart <= 0 || hwStart > 99) hwStart = 90;
                if (hwStop <= 0 || hwStop > 100) hwStop = 100;

                if (!hwEnabled)
                {
                    hwMode = BatteryChargeMode.Maximum;
                }
                else if (hwStart == 70 && hwStop == 80)
                {
                    hwMode = BatteryChargeMode.Recommended;
                }
                else
                {
                    hwMode = BatteryChargeMode.Custom;
                }
            }

            if (savedModeRaw.HasValue && Enum.IsDefined(typeof(BatteryChargeMode), savedModeRaw.Value))
            {
                var savedMode = (BatteryChargeMode)savedModeRaw.Value;
                bool enabled;
                int start;
                int stop;

                if (savedMode == BatteryChargeMode.Recommended)
                {
                    enabled = true;
                    start = 70;
                    stop = 80;
                }
                else if (savedMode == BatteryChargeMode.Custom)
                {
                    enabled = true;
                    start = Math.Max(40, Math.Min(98, savedStartRaw ?? 70));
                    stop = Math.Max(Math.Max(50, start + 1), Math.Min(100, savedStopRaw ?? 80));
                }
                else
                {
                    enabled = false;
                    start = Math.Max(40, Math.Min(99, savedStartRaw ?? 90));
                    stop = Math.Max(50, Math.Min(100, savedStopRaw ?? 100));
                }

                needsHardwareResync = !hasValidHw
                    || hwEnabled != enabled
                    || (enabled && (hwStart != start || hwStop != stop));

                return new BatteryChargeStatus
                {
                    Enabled = enabled,
                    StartThreshold = start,
                    StopThreshold = stop,
                    Mode = savedMode
                };
            }

            needsHardwareResync = false;
            if (hasValidHw)
            {
                return new BatteryChargeStatus
                {
                    Enabled = hwEnabled,
                    StartThreshold = hwStart,
                    StopThreshold = hwStop,
                    Mode = hwMode
                };
            }

            return new BatteryChargeStatus
            {
                Enabled = false,
                StartThreshold = 90,
                StopThreshold = 100,
                Mode = BatteryChargeMode.Maximum
            };
        }

        public static BatteryChargeStatus GetStatus()
        {
            try
            {
                int? savedMode = Microsoft.Win32.Registry.GetValue(AppRegistryKey, "BatteryMode", null) as int?;
                int? savedStart = Microsoft.Win32.Registry.GetValue(AppRegistryKey, "BatteryStart", null) as int?;
                int? savedStop = Microsoft.Win32.Registry.GetValue(AppRegistryKey, "BatteryStop", null) as int?;

                int data = 0;
                bool hwReadSucceeded = false;
                try
                {
                    int ret = GetDCHU_Data_Integer(119, ref data);
                    hwReadSucceeded = ret == 0 || data > 0;
                }
                catch (Exception ex)
                {
                    AppLogger.Log("BatteryControl.GetStatus.HardwareRead", ex);
                }

                BatteryChargeStatus status = ResolveEffectiveChargeStatus(
                    savedMode,
                    savedStart,
                    savedStop,
                    hwReadSucceeded,
                    data,
                    out bool needsHardwareResync);

                if (needsHardwareResync && MonotonicClock.ElapsedMs(_lastHardwareResyncTicks) >= 5000.0)
                {
                    _lastHardwareResyncTicks = MonotonicClock.NowTicks();
                    WriteChargeModeToHardware(status.Mode, status.StartThreshold, status.StopThreshold);
                }

                _lastKnownSmartCharge = status.Enabled;
                return status;
            }
            catch (Exception ex)
            {
                AppLogger.Log("BatteryControl.GetStatus", ex);
            }

            return new BatteryChargeStatus
            {
                Enabled = false,
                StartThreshold = 90,
                StopThreshold = 100,
                Mode = BatteryChargeMode.Maximum
            };
        }

        private static void WriteChargeModeToHardware(BatteryChargeMode mode, int start, int stop)
        {
            if (mode == BatteryChargeMode.Maximum)
            {
                // Disable FlexiCharger: command 118, arg 0x05000000
                SetDCHU_Data(118, new byte[4] { 0, 0, 0, 5 }, 4);
                return;
            }

            // Set thresholds: command 118, arg: 0x06000000 | (stop << 8) | start
            SetDCHU_Data(118, new byte[4] { (byte)start, (byte)stop, 0, 6 }, 4);

            // Enable FlexiCharger: command 118, arg 0x05000001
            SetDCHU_Data(118, new byte[4] { 1, 0, 0, 5 }, 4);
        }

        public static bool SetChargeMode(BatteryChargeMode mode, int customStart = 90, int customStop = 100)
        {
            try
            {
                if (mode == BatteryChargeMode.Maximum)
                {
                    PersistBatterySettings(mode, customStart, customStop);
                    _lastHardwareResyncTicks = MonotonicClock.NowTicks();
                    WriteChargeModeToHardware(BatteryChargeMode.Maximum, 90, 100);
                    return true;
                }

                int start = mode == BatteryChargeMode.Recommended ? 70 : customStart;
                int stop = mode == BatteryChargeMode.Recommended ? 80 : customStop;

                if (start >= stop) return false;
                start = Math.Max(40, Math.Min(99, start));
                stop = Math.Max(50, Math.Min(100, stop));

                PersistBatterySettings(mode, start, stop);
                _lastHardwareResyncTicks = MonotonicClock.NowTicks();
                WriteChargeModeToHardware(mode, start, stop);
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Log("BatteryControl.SetChargeMode", ex);
                return false;
            }
        }

        private static void PersistBatterySettings(BatteryChargeMode mode, int start, int stop)
        {
            _lastKnownSmartCharge = mode != BatteryChargeMode.Maximum;
            try
            {
                Microsoft.Win32.Registry.SetValue(AppRegistryKey, "BatteryMode", (int)mode, Microsoft.Win32.RegistryValueKind.DWord);
                if (mode != BatteryChargeMode.Maximum)
                {
                    Microsoft.Win32.Registry.SetValue(AppRegistryKey, "BatteryStart", start, Microsoft.Win32.RegistryValueKind.DWord);
                    Microsoft.Win32.Registry.SetValue(AppRegistryKey, "BatteryStop", stop, Microsoft.Win32.RegistryValueKind.DWord);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("BatteryControl.PersistBatterySettings", ex);
            }
        }

        public static bool IsSmartChargeEnabled()
        {
            if (_lastKnownSmartCharge.HasValue)
            {
                return _lastKnownSmartCharge.Value;
            }

            try
            {
                object val = Microsoft.Win32.Registry.GetValue(AppRegistryKey, "BatteryMode", 0);
                return val is int intMode && intMode != 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Maps battery percent and state to Segoe Fluent Icons glyphs (EBA0..EBAA idle, EBAB..EBB5 charging, EBB6..EBC0 smart charge heart).</summary>
        public static string ResolveBatteryIconGlyph(int percent, bool isCharging, bool smartCharge = false)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            int step = (int)Math.Round(clamped / 10.0, MidpointRounding.AwayFromZero);
            int baseCodePoint;
            if (isCharging)
            {
                baseCodePoint = 0xEBAB;
            }
            else if (smartCharge)
            {
                baseCodePoint = 0xEBB6;
            }
            else
            {
                baseCodePoint = 0xEBA0;
            }
            return char.ConvertFromUtf32(baseCodePoint + Math.Max(0, Math.Min(10, step)));
        }
    }
}
