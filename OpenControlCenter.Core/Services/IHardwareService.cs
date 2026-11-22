#nullable enable
using System;
using OpenControlCenter.Controls;

namespace OpenControlCenter.Services
{
    public interface IClevoHardwareService
    {
        bool IsSimulated { get; }

        event Action<Fan.Mode>? FanProfileChanged;
        event Action<PowerMode.Mode>? PowerProfileChanged;
        event Action<bool>? PowerLineChanged;
        event Action? BacklightChanged;
        event Action? HardwareStateChanged;

        void InitializeHardware(bool autoInitializeEvents = true);
        void ShutdownHardware();

        // Fans & Thermals
        FanSnapshot GetFanSnapshot();
        FanTelemetrySnapshot GetFanTelemetry();
        void SetFanMode(Fan.Mode mode);
        void TriggerAntiDust();
        void ToggleAutoMaxFan();
        void SetFanOffset(byte offset);
        void ApplyCustomFanCurves(FanCurveData cpu, FanCurveData gpu);
        FanCurveData GetDefaultFanCurve();

        // Power & System Tools
        PowerMode.Mode GetPowerMode();
        void SetPowerMode(PowerMode.Mode mode);
        PowerMode.Mode CyclePowerMode();
        void SetEnergyStar(bool enable);
        void SetDynamicTuning(bool enable);

        SystemControlSnapshot GetSystemControlSnapshot();
        bool SetBatteryChargeMode(BatteryChargeMode mode, int customStart = 90, int customStop = 100);
        void SetCpuPowerOffset(int watts);
        void SetGpuTgpOffset(int watts);
        void SetGpuMuxMode(bool discreteOnly);
        void SetWakeOnLan(bool enable);
        void SetEthernetLed(bool enable);
        bool ResetUsbHub();
        bool SetRefreshRate(int hz);

        bool SetWinKeyLock(bool enable);
        bool ToggleWinKeyLock();
        bool SetSwapWinFn(bool enable);
        bool SetFnLock(bool enable);
        bool SetTouchpadEnabled(bool enable);
        bool ToggleTouchpad();
        bool SetCameraEnabled(bool enable);
        bool ToggleCamera();
        bool SetMicrophoneEnabled(bool enable);
        bool ToggleMicrophone();
        bool SetAirplaneMode(bool enable);
        void ToggleCapsLock();
        void ToggleNumLock();
        void ToggleScrollLock();
        void ResetKeyboardPreferences();
        void ApplyFactoryDefaults();
        void HandleSystemPowerBroadcast(bool isAcOnline);
        void CheckAndSyncFanFromHardware();

        // Keyboard Lighting
        KeyboardSnapshot GetKeyboardSnapshot();
        void SetBacklightOn(bool on);
        void SetBrightnessStep(int step);
        void SetStaticColor(byte r, byte g, byte b, int zoneIndex = -1, bool persist = true);
        void SetAnimationActive(bool active);
        void SetSoftwareEffectsAllowed(bool allow);
        void SelectEffect(KeyboardEffect effect);
        void SetAnimationSpeed(int speed);
        void SetBootEffectOverride(bool enable);
        void SetSleepTimeout(int totalSeconds);
        void SetLightBar(bool enable, byte r, byte g, byte b, byte brightnessPercent);
        void SetLogoLed(bool enable, byte r, byte g, byte b);
        void SetTouchpadLed(bool enable, byte r, byte g, byte b);

        // Driver, Startup & System Info
        SystemInfoSnapshot GetSystemInfo();
        bool IsDriverWorking();
        bool VerifyDriverPackage(out string? failureReason);
        bool InstallDriver(out bool rebootRequired, bool force = false);
        bool UninstallDriver();
        void RestartComputer();
        bool IsRunAtStartupEnabled();
        bool SetRunAtStartup(bool enable);
    }
}
