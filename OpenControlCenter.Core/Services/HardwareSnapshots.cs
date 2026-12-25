#nullable enable
using System;
using System.Collections.Generic;
using OpenControlCenter.Controls;
using OpenControlCenter.Utility;

namespace OpenControlCenter.Services
{
    public readonly record struct ClevoRgbColor(byte R, byte G, byte B);

    public sealed record FanModeCapabilities(
        bool IsAutoSupported,
        bool IsMaxSupported,
        bool IsAntiDustSupported,
        bool IsMaxQSupported,
        bool IsCustomSupported);

    public sealed record FanCurveData(int[] Temps, byte[] Duties);

    public readonly record struct FanTelemetrySnapshot(FanInfo CpuFan, FanInfo Gpu1Fan, FanInfo Gpu2Fan, bool HasThirdFan);

    public sealed class FanSnapshot
    {
        public Fan.Mode Mode { get; init; } = Fan.Mode.Auto;
        public byte Offset { get; init; }
        public bool OffsetSupported { get; init; } = true;
        public bool HasThirdFan { get; init; }
        public FanModeCapabilities SupportedModes { get; init; } = new(true, true, false, false, true);
        public FanInfo CpuFan { get; init; }
        public FanInfo Gpu1Fan { get; init; }
        public FanInfo Gpu2Fan { get; init; }
    }

    public sealed record KeyboardZoneColors(
        ClevoRgbColor All,
        ClevoRgbColor Left,
        ClevoRgbColor Center,
        ClevoRgbColor Right,
        bool PerZoneActive);

    public sealed class KeyboardSnapshot
    {
        public KeyboardHardwareCapabilities Capabilities { get; init; } = new();
        public bool LightOn { get; init; } = true;
        public int BrightnessStep { get; init; } = 4;
        public byte RawBrightness { get; init; } = 255;
        public ClevoRgbColor StaticColor { get; init; } = new(0, 0, 255);
        public KeyboardZoneColors Zones { get; init; } = new(
            new(0, 0, 255),
            new(0, 0, 255),
            new(0, 0, 255),
            new(0, 0, 255),
            false);

        public bool AnimationActive { get; init; }
        public bool SoftwareEffectsAllowed { get; init; } = true;
        public bool IsRunningOnBattery { get; init; }
        public int AnimationSpeed { get; init; } = 2; // 1=Slow, 2=Normal, 3=Fast
        public KeyboardEffect? ActiveEffect { get; init; }
        public KeyboardEffect[] AvailableEffects { get; init; } = Array.Empty<KeyboardEffect>();
        public ClevoRgbColor? LiveEffectColor { get; init; }
        public byte? LiveEffectBrightness { get; init; }

        public bool BootEffectOverride { get; init; }
        public int SleepTimeoutSeconds { get; init; } = 30;
        public bool SleepTimerSupported { get; init; } = true;

        public bool LightBarSupported { get; init; }
        public bool LightBarEnabled { get; init; }
        public bool LogoLedSupported { get; init; }
        public bool LogoLedEnabled { get; init; }
        public bool TouchpadLedSupported { get; init; }
        public bool TouchpadLedEnabled { get; init; }
    }

    public sealed class SystemControlSnapshot
    {
        public PowerMode.Mode PowerMode { get; init; } = OpenControlCenter.Controls.PowerMode.Mode.Entertainment;
        public bool EnergyStarSupported { get; init; }
        public bool EnergyStarEnabled { get; init; }
        public bool DynamicTuningSupported { get; init; }
        public bool DynamicTuningEnabled { get; init; }

        public BatteryChargeStatus BatteryCharge { get; init; }
        public BatteryTelemetry BatteryTelemetry { get; init; } = new();
        public int BatteryPercent { get; init; } = 100;

        public bool CpuPowerSupported { get; init; }
        public int CpuPowerOffset { get; init; }
        public string CpuModel { get; init; } = string.Empty;

        public bool NvidiaPresent { get; init; }
        public int GpuTgpOffset { get; init; }
        public string GpuModel { get; init; } = string.Empty;

        public bool CpuOcSupported { get; init; }
        public bool CpuOcEnabled { get; init; }
        public bool GpuOcAllModesSupported { get; init; }
        public bool GpuOcAllModesEnabled { get; init; }
        public bool XmpSupported { get; init; }
        public bool XmpEnabled { get; init; }

        public bool GpuMuxSupported { get; init; }
        public bool GpuMuxDiscreteOnly { get; init; }

        public bool WakeOnLanSupported { get; init; }
        public bool WakeOnLanEnabled { get; init; }
        public bool EthernetLedSupported { get; init; }
        public bool EthernetLedEnabled { get; init; }
        public bool UsbResetSupported { get; init; }

        public int CurrentRefreshRate { get; init; } = 60;
        public int[] AvailableRefreshRates { get; init; } = new[] { 60 };

        public bool WinKeyLocked { get; init; }
        public bool SwapWinFn { get; init; }
        public bool SwapWinFnSupported { get; init; } = true;
        public bool FnLocked { get; init; }
        public bool TouchpadEnabled { get; init; } = true;
        public bool CameraEnabled { get; init; } = true;
        public bool MicrophoneEnabled { get; init; } = true;
        public bool AirplaneModeEnabled { get; init; }
        public bool CapsLockOn { get; init; }
        public bool NumLockOn { get; init; }
        public bool ScrollLockOn { get; init; }
    }

    public sealed class SystemInfoSnapshot
    {
        public bool DriverWorking { get; init; }
        public bool DriverPackageValid { get; init; }
        public string? DriverPackageError { get; init; }
        public string? AcpiBridgeVersion { get; init; }
        public string? AcpiBridge1Version { get; init; }
        public string CpuName { get; init; } = string.Empty;
        public string GpuName { get; init; } = string.Empty;
        public string EcVersion { get; init; } = "—";
        public IReadOnlyList<CapabilityItem> Capabilities { get; init; } = Array.Empty<CapabilityItem>();
    }
}
