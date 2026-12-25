#nullable enable
using System;
using System.Collections.Generic;
using OpenControlCenter.Controls;
using OpenControlCenter.Utility;

namespace OpenControlCenter.Services
{
    public sealed class SimulatedClevoHardwareService : IClevoHardwareService
    {
        private readonly object _lock = new();
        private readonly double _simStartMs = MonotonicClock.NowMs();
        private readonly bool _hideSimulatedMarkers;

        public SimulatedClevoHardwareService(bool hideSimulatedMarkers = false)
        {
            _hideSimulatedMarkers = hideSimulatedMarkers;
        }

        private Fan.Mode _fanMode = Fan.Mode.Auto;
        private Fan.Mode _savedPersistentFanMode = Fan.Mode.Auto;
        private byte _fanOffset = 10;
        private FanCurveData _cpuCurve = new(new[] { 40, 60, 80, 95 }, new byte[] { 35, 50, 80, 100 });
        private FanCurveData _gpuCurve = new(new[] { 40, 60, 80, 95 }, new byte[] { 30, 50, 80, 100 });
        private bool _antiDustSupported;
        private bool _maxQSupported;

        private PowerMode.Mode _powerMode = PowerMode.Mode.Entertainment;
        private bool _energyStar = true;
        private bool _dynamicTuning = true;

        private BatteryChargeMode _batteryMode = BatteryChargeMode.Recommended;
        private int _batteryStart = 70;
        private int _batteryStop = 80;

        private int _cpuPowerOffset = 10;
        private int _gpuTgpOffset = 15;
        private bool _gpuMuxDiscreteOnly;
        private bool _wol;
        private bool _ethLed = true;
        private int _refreshRate = 144;

        private bool _winKeyLocked;
        private bool _swapWinFn;
        private bool _fnLocked = true;
        private bool _touchpadEnabled = true;
        private bool _cameraEnabled = true;
        private bool _micEnabled = true;
        private bool _airplaneMode;
        private bool _capsLock;
        private bool _numLock = true;
        private bool _scrollLock;

        private readonly KeyboardHardwareCapabilities _kbCaps = new()
        {
            SupportsBacklight = true,
            SupportsRgb = true,
            SupportsHardwareEffects = true,
            SupportsMultiZone = true,
            ZoneCount = 3,
            SupportsBootEffectOverride = true,
            SupportsIteDirectHid = false,
            SupportsLightBar = false,
            MaxBrightnessLevels = 4,
            KeyboardTypeName = "Multi-Line RGB (3-Zone)",
            RawKbType = 3
        };

        private bool _kbLightOn = true;
        private int _kbBrightnessStep = 4;
        private ClevoRgbColor _kbAll = new(59, 130, 246);
        private ClevoRgbColor _kbLeft = new(59, 130, 246);
        private ClevoRgbColor _kbCenter = new(139, 92, 246);
        private ClevoRgbColor _kbRight = new(6, 182, 212);
        private bool _kbPerZone = true;
        private bool _kbAnimActive = true;
        private bool _kbSoftwareAllowed = true;
        private bool _isAcOnline = true;
        private int _kbAnimSpeed = 2;
        private KeyboardEffect? _kbActiveEffect = KeyboardEffects.SoftwareBreathColor;
        private bool _kbBootEffect;
        private int _kbSleepSeconds = 300;
        private bool _lightBarEnabled;
        private bool _logoLedEnabled;
        private bool _touchpadLedEnabled;
        private bool _runAtStartup = true;

        public bool IsSimulated => true;

        public event Action<Fan.Mode>? FanProfileChanged;
        public event Action<PowerMode.Mode>? PowerProfileChanged;
        public event Action<bool>? PowerLineChanged;
        public event Action? BacklightChanged;
        public event Action? HardwareStateChanged;

        public void ConfigureFanSupport(bool antiDustSupported, bool maxQSupported)
        {
            lock (_lock)
            {
                _antiDustSupported = antiDustSupported;
                _maxQSupported = maxQSupported;
            }
            HardwareStateChanged?.Invoke();
        }

        public void InitializeHardware(bool autoInitializeEvents = true)
        {
        }

        public void ShutdownHardware()
        {
        }

        public FanSnapshot GetFanSnapshot()
        {
            lock (_lock)
            {
                (FanInfo cpu, FanInfo gpu1, FanInfo gpu2) = ComputeSimulatedFans();
                return new FanSnapshot
                {
                    Mode = _fanMode,
                    Offset = _fanOffset,
                    OffsetSupported = true,
                    HasThirdFan = false,
                    SupportedModes = new FanModeCapabilities(
                        IsAutoSupported: true,
                        IsMaxSupported: true,
                        IsAntiDustSupported: _antiDustSupported,
                        IsMaxQSupported: _maxQSupported,
                        IsCustomSupported: true),
                    CpuFan = cpu,
                    Gpu1Fan = gpu1,
                    Gpu2Fan = gpu2
                };
            }
        }

        public FanTelemetrySnapshot GetFanTelemetry()
        {
            lock (_lock)
            {
                (FanInfo cpu, FanInfo gpu1, FanInfo gpu2) = ComputeSimulatedFans();
                return new FanTelemetrySnapshot(cpu, gpu1, gpu2, HasThirdFan: false);
            }
        }

        private (FanInfo Cpu, FanInfo Gpu1, FanInfo Gpu2) ComputeSimulatedFans()
        {
            double phase = (MonotonicClock.NowMs() - _simStartMs) * 0.00025;
            int modeBias = _powerMode switch
            {
                PowerMode.Mode.Quiet => -10,
                PowerMode.Mode.Powersaving => -12,
                PowerMode.Mode.Performance => 12,
                _ => 0
            };

            int cpuTemp = Math.Clamp((int)Math.Round(62 + modeBias + Math.Sin(phase) * 5.0), 34, 96);
            int gpuTemp = Math.Clamp((int)Math.Round(55 + modeBias + Math.Cos(phase * 0.8) * 4.0), 32, 92);

            int cpuDuty = ComputeSimulatedDuty(_cpuCurve, cpuTemp);
            int gpuDuty = ComputeSimulatedDuty(_gpuCurve, gpuTemp);

            int cpuRpm = (int)Math.Round(cpuDuty / 100.0 * 5200.0);
            int gpuRpm = (int)Math.Round(gpuDuty / 100.0 * 5100.0);

            FanInfo cpu = FanCurveMath.ToFanInfo(_cpuCurve, cpuRpm, cpuTemp, cpuDuty);
            FanInfo gpu = FanCurveMath.ToFanInfo(_gpuCurve, gpuRpm, gpuTemp, gpuDuty);
            return (cpu, gpu, gpu);
        }

        private int ComputeSimulatedDuty(FanCurveData curve, int temp)
        {
            int raw = _fanMode switch
            {
                Fan.Mode.Max => 100,
                Fan.Mode.MaxQ => Math.Min(65, FanCurveMath.EvaluateDuty(curve, temp)),
                Fan.Mode.Custom => FanCurveMath.EvaluateDuty(curve, temp),
                _ => FanCurveMath.EvaluateDuty(curve, temp)
            };

            if (_fanMode != Fan.Mode.Max)
            {
                raw = Math.Clamp(raw + _fanOffset / 4, 20, 100);
            }
            return raw;
        }

        public void SetFanMode(Fan.Mode mode)
        {
            lock (_lock)
            {
                if (mode == Fan.Mode.MaxQ && !_maxQSupported) return;
                _fanMode = mode;
                if (mode != Fan.Mode.Max)
                {
                    _savedPersistentFanMode = mode;
                }
            }
            OsdOverlay.ShowFan(mode);
            FanProfileChanged?.Invoke(mode);
            HardwareStateChanged?.Invoke();
        }

        public void TriggerAntiDust()
        {
            lock (_lock)
            {
                if (!_antiDustSupported) return;
            }
            OsdOverlay.ShowFanAntiDust();
        }

        public void ToggleAutoMaxFan()
        {
            Fan.Mode next;
            lock (_lock)
            {
                next = _fanMode == Fan.Mode.Max ? _savedPersistentFanMode : Fan.Mode.Max;
                _fanMode = next;
            }
            OsdOverlay.ShowFan(next);
            FanProfileChanged?.Invoke(next);
            HardwareStateChanged?.Invoke();
        }

        public void SetFanOffset(byte offset)
        {
            lock (_lock)
            {
                _fanOffset = Math.Min((byte)100, offset);
            }
        }

        public void ApplyCustomFanCurves(FanCurveData cpu, FanCurveData gpu)
        {
            lock (_lock)
            {
                _cpuCurve = FanCurveMath.ClampCurve(cpu.Temps, cpu.Duties);
                _gpuCurve = FanCurveMath.ClampCurve(gpu.Temps, gpu.Duties);
                _fanMode = Fan.Mode.Custom;
                _savedPersistentFanMode = Fan.Mode.Custom;
            }
            OsdOverlay.ShowFan(Fan.Mode.Custom);
            FanProfileChanged?.Invoke(Fan.Mode.Custom);
            HardwareStateChanged?.Invoke();
        }

        public FanCurveData GetDefaultFanCurve() => FanCurveMath.ClampCurve(new[] { 40, 60, 80, 100 }, new byte[] { 35, 50, 85, 100 });

        public PowerMode.Mode GetPowerMode()
        {
            lock (_lock) return _powerMode;
        }

        public void SetPowerMode(PowerMode.Mode mode)
        {
            lock (_lock) _powerMode = mode;
            OsdOverlay.ShowPowerMode(mode);
            PowerProfileChanged?.Invoke(mode);
            HardwareStateChanged?.Invoke();
        }

        public PowerMode.Mode CyclePowerMode()
        {
            PowerMode.Mode next;
            lock (_lock)
            {
                _powerMode = _powerMode switch
                {
                    PowerMode.Mode.Quiet => PowerMode.Mode.Powersaving,
                    PowerMode.Mode.Powersaving => PowerMode.Mode.Entertainment,
                    PowerMode.Mode.Entertainment => PowerMode.Mode.Performance,
                    _ => PowerMode.Mode.Quiet
                };
                next = _powerMode;
            }
            OsdOverlay.ShowPowerMode(next);
            PowerProfileChanged?.Invoke(next);
            return next;
        }

        public void SetEnergyStar(bool enable) { lock (_lock) _energyStar = enable; }
        public void SetDynamicTuning(bool enable) { lock (_lock) _dynamicTuning = enable; }

        public SystemControlSnapshot GetSystemControlSnapshot()
        {
            lock (_lock)
            {
                return new SystemControlSnapshot
                {
                    PowerMode = _powerMode,
                    EnergyStarSupported = true,
                    EnergyStarEnabled = _energyStar,
                    DynamicTuningSupported = true,
                    DynamicTuningEnabled = _dynamicTuning,
                    BatteryCharge = new BatteryChargeStatus
                    {
                        Enabled = _batteryMode != BatteryChargeMode.Maximum,
                        Mode = _batteryMode,
                        StartThreshold = _batteryStart,
                        StopThreshold = _batteryStop
                    },
                    BatteryTelemetry = new BatteryTelemetry
                    {
                        VoltageMv = 15840,
                        ChargeRateMw = _isAcOnline && _batteryMode == BatteryChargeMode.Maximum ? 22500 : 0,
                        DischargeRateMw = !_isAcOnline ? 18400 : 0,
                        IsCharging = _isAcOnline && _batteryMode == BatteryChargeMode.Maximum,
                        IsDischarging = !_isAcOnline,
                        PowerOnline = _isAcOnline
                    },
                    BatteryPercent = 78,
                    CpuPowerSupported = true,
                    CpuPowerOffset = _cpuPowerOffset,
                    CpuModel = FormatSimulatedModel("Intel Core i7-13700H"),
                    NvidiaPresent = true,
                    GpuTgpOffset = _gpuTgpOffset,
                    GpuModel = FormatSimulatedModel("NVIDIA GeForce RTX 4060 Laptop GPU"),
                    CpuOcSupported = false,
                    GpuOcAllModesSupported = false,
                    XmpSupported = false,
                    GpuMuxSupported = true,
                    GpuMuxDiscreteOnly = _gpuMuxDiscreteOnly,
                    WakeOnLanSupported = true,
                    WakeOnLanEnabled = _wol,
                    EthernetLedSupported = true,
                    EthernetLedEnabled = _ethLed,
                    UsbResetSupported = true,
                    CurrentRefreshRate = _refreshRate,
                    AvailableRefreshRates = new[] { 60, 144 },
                    WinKeyLocked = _winKeyLocked,
                    SwapWinFn = _swapWinFn,
                    SwapWinFnSupported = true,
                    FnLocked = _fnLocked,
                    TouchpadEnabled = _touchpadEnabled,
                    CameraEnabled = _cameraEnabled,
                    MicrophoneEnabled = _micEnabled,
                    AirplaneModeEnabled = _airplaneMode,
                    CapsLockOn = _capsLock,
                    NumLockOn = _numLock,
                    ScrollLockOn = _scrollLock
                };
            }
        }

        public bool SetBatteryChargeMode(BatteryChargeMode mode, int customStart = 90, int customStop = 100)
        {
            lock (_lock)
            {
                int start = mode switch
                {
                    BatteryChargeMode.Maximum => 90,
                    BatteryChargeMode.Recommended => 70,
                    _ => Math.Clamp(customStart, 40, 99)
                };
                int stop = mode switch
                {
                    BatteryChargeMode.Maximum => 100,
                    BatteryChargeMode.Recommended => 80,
                    _ => Math.Clamp(customStop, 50, 100)
                };
                if (mode == BatteryChargeMode.Custom && start >= stop) return false;
                _batteryMode = mode;
                _batteryStart = start;
                _batteryStop = stop;
                return true;
            }
        }

        public void SetCpuPowerOffset(int watts) { lock (_lock) _cpuPowerOffset = Math.Clamp(watts, 0, 25); }
        public void SetGpuTgpOffset(int watts) { lock (_lock) _gpuTgpOffset = Math.Clamp(watts, 0, 25); }
        public void SetGpuMuxMode(bool discreteOnly) { lock (_lock) _gpuMuxDiscreteOnly = discreteOnly; }
        public void SetWakeOnLan(bool enable) { lock (_lock) _wol = enable; }
        public void SetEthernetLed(bool enable) { lock (_lock) _ethLed = enable; }
        public bool ResetUsbHub() => true;

        public bool SetRefreshRate(int hz)
        {
            lock (_lock)
            {
                if (hz != 60 && hz != 144) return false;
                _refreshRate = hz;
                return true;
            }
        }

        public bool SetWinKeyLock(bool enable)
        {
            lock (_lock) _winKeyLocked = enable;
            OsdOverlay.ShowWinKeyLock(enable);
            HardwareStateChanged?.Invoke();
            return enable;
        }

        public bool ToggleWinKeyLock()
        {
            bool next;
            lock (_lock) next = !_winKeyLocked;
            return SetWinKeyLock(next);
        }

        public bool SetSwapWinFn(bool enable)
        {
            lock (_lock) _swapWinFn = enable;
            HardwareStateChanged?.Invoke();
            return enable;
        }

        public bool SetFnLock(bool enable)
        {
            lock (_lock) _fnLocked = enable;
            OsdOverlay.ShowFnLock(enable);
            HardwareStateChanged?.Invoke();
            return enable;
        }

        public bool SetTouchpadEnabled(bool enable)
        {
            lock (_lock) _touchpadEnabled = enable;
            OsdOverlay.ShowTouchpad(enable);
            HardwareStateChanged?.Invoke();
            return enable;
        }

        public bool ToggleTouchpad()
        {
            bool next;
            lock (_lock) next = !_touchpadEnabled;
            return SetTouchpadEnabled(next);
        }

        public bool SetCameraEnabled(bool enable)
        {
            lock (_lock) _cameraEnabled = enable;
            OsdOverlay.ShowCamera(enable);
            HardwareStateChanged?.Invoke();
            return enable;
        }

        public bool ToggleCamera()
        {
            bool next;
            lock (_lock) next = !_cameraEnabled;
            return SetCameraEnabled(next);
        }

        public bool SetMicrophoneEnabled(bool enable)
        {
            lock (_lock) _micEnabled = enable;
            OsdOverlay.ShowMicrophone(enable);
            HardwareStateChanged?.Invoke();
            return enable;
        }

        public bool ToggleMicrophone()
        {
            bool next;
            lock (_lock) next = !_micEnabled;
            return SetMicrophoneEnabled(next);
        }

        public bool SetAirplaneMode(bool enable)
        {
            lock (_lock) _airplaneMode = enable;
            OsdOverlay.ShowAirplane(enable);
            HardwareStateChanged?.Invoke();
            return enable;
        }

        public void ToggleCapsLock()
        {
            bool next;
            lock (_lock) next = _capsLock = !_capsLock;
            OsdOverlay.ShowCaps(next);
            HardwareStateChanged?.Invoke();
        }

        public void ToggleNumLock()
        {
            bool next;
            lock (_lock) next = _numLock = !_numLock;
            OsdOverlay.ShowNum(next);
            HardwareStateChanged?.Invoke();
        }

        public void ToggleScrollLock()
        {
            bool next;
            lock (_lock) next = _scrollLock = !_scrollLock;
            OsdOverlay.ShowScroll(next);
            HardwareStateChanged?.Invoke();
        }

        public void ResetKeyboardPreferences()
        {
            lock (_lock)
            {
                _fnLocked = false;
                _winKeyLocked = false;
                _swapWinFn = false;
            }
        }

        public void ApplyFactoryDefaults()
        {
            lock (_lock)
            {
                _fanMode = Fan.Mode.Auto;
                _fanOffset = 0;
                _cpuCurve = GetDefaultFanCurve();
                _gpuCurve = GetDefaultFanCurve();
                _powerMode = PowerMode.Mode.Entertainment;
                _batteryMode = BatteryChargeMode.Maximum;
                _batteryStart = 90;
                _batteryStop = 100;
                _kbLightOn = true;
                _kbBrightnessStep = 4;
                _kbAll = new(0, 0, 255);
                _kbLeft = _kbAll;
                _kbCenter = _kbAll;
                _kbRight = _kbAll;
                _kbPerZone = false;
                _kbAnimActive = false;
                _kbSoftwareAllowed = false;
                _kbActiveEffect = null;
                _kbBootEffect = false;
                _kbSleepSeconds = 30;
                _winKeyLocked = false;
                _swapWinFn = false;
                _fnLocked = false;
                _touchpadEnabled = true;
            }
            HardwareStateChanged?.Invoke();
        }

        public void HandleSystemPowerBroadcast(bool isAcOnline)
        {
            lock (_lock)
            {
                _isAcOnline = isAcOnline;
                if (!isAcOnline && _kbActiveEffect != null && _kbActiveEffect.IsSoftware)
                {
                    _kbSoftwareAllowed = false;
                }
                else if (isAcOnline)
                {
                    _kbSoftwareAllowed = true;
                }
            }
            PowerLineChanged?.Invoke(isAcOnline);
            HardwareStateChanged?.Invoke();
        }

        public void CheckAndSyncFanFromHardware()
        {
        }

        public KeyboardSnapshot GetKeyboardSnapshot()
        {
            lock (_lock)
            {
                bool effectiveSw = _isAcOnline && _kbSoftwareAllowed;
                KeyboardEffect[] available = KeyboardEffects.GetAvailableEffects(_kbCaps, effectiveSw);
                byte rawBrightness = (byte)(_kbBrightnessStep switch
                {
                    0 => 0,
                    1 => 64,
                    2 => 128,
                    3 => 192,
                    _ => 255
                });

                KeyboardEffect? activeEffect = _kbAnimActive ? _kbActiveEffect : null;
                if (activeEffect != null && activeEffect.IsSoftware && (!effectiveSw || !_isAcOnline))
                {
                    activeEffect = null;
                }

                ClevoRgbColor? liveColor = null;
                byte? liveBrightness = null;
                if (_kbLightOn && activeEffect != null)
                {
                    int durationMs = _kbAnimSpeed switch { 1 => 5000, 3 => 1000, _ => 2500 };
                    double elapsedMs = Environment.TickCount64;
                    if (KeyboardEffectPreviewSampler.TryComputeEffectColor(
                        new EffectSampleRequest(activeEffect.Id, durationMs, elapsedMs, _kbAll, rawBrightness),
                        out EffectSampleResult sample))
                    {
                        liveColor = sample.Color;
                        liveBrightness = sample.Brightness;
                    }
                }

                return new KeyboardSnapshot
                {
                    Capabilities = _kbCaps,
                    LightOn = _kbLightOn,
                    BrightnessStep = _kbLightOn ? _kbBrightnessStep : 0,
                    RawBrightness = _kbLightOn ? rawBrightness : (byte)0,
                    StaticColor = _kbAll,
                    Zones = new KeyboardZoneColors(_kbAll, _kbLeft, _kbCenter, _kbRight, _kbPerZone),
                    AnimationActive = _kbAnimActive && activeEffect != null,
                    SoftwareEffectsAllowed = effectiveSw,
                    IsRunningOnBattery = !_isAcOnline,
                    AnimationSpeed = _kbAnimSpeed,
                    ActiveEffect = activeEffect,
                    AvailableEffects = available,
                    LiveEffectColor = liveColor,
                    LiveEffectBrightness = liveBrightness,
                    BootEffectOverride = _kbBootEffect,
                    SleepTimeoutSeconds = _kbSleepSeconds,
                    SleepTimerSupported = true,
                    LightBarSupported = false,
                    LightBarEnabled = _lightBarEnabled,
                    LogoLedSupported = false,
                    LogoLedEnabled = _logoLedEnabled,
                    TouchpadLedSupported = false,
                    TouchpadLedEnabled = _touchpadLedEnabled
                };
            }
        }

        public void SetBacklightOn(bool on)
        {
            lock (_lock)
            {
                _kbLightOn = on;
                if (on && _kbBrightnessStep == 0) _kbBrightnessStep = 4;
            }
            BacklightChanged?.Invoke();
        }

        public void SetBrightnessStep(int step)
        {
            lock (_lock)
            {
                _kbBrightnessStep = Math.Clamp(step, 0, 4);
                _kbLightOn = _kbBrightnessStep > 0;
            }
            BacklightChanged?.Invoke();
        }

        public void SetStaticColor(byte r, byte g, byte b, int zoneIndex = -1, bool persist = true)
        {
            lock (_lock)
            {
                var c = new ClevoRgbColor(r, g, b);
                if (zoneIndex is >= 0 and <= 2)
                {
                    _kbPerZone = true;
                    if (zoneIndex == 0) { _kbLeft = c; _kbAll = c; }
                    else if (zoneIndex == 1) _kbCenter = c;
                    else _kbRight = c;
                }
                else
                {
                    _kbPerZone = false;
                    _kbAll = c;
                    _kbLeft = c;
                    _kbCenter = c;
                    _kbRight = c;
                }
            }
            BacklightChanged?.Invoke();
        }

        public void SetAnimationActive(bool active)
        {
            lock (_lock)
            {
                _kbAnimActive = active;
                if (active)
                {
                    _kbLightOn = true;
                    if (_kbBrightnessStep == 0) _kbBrightnessStep = 4;
                    if (_kbActiveEffect == null)
                    {
                        var available = KeyboardEffects.GetAvailableEffects(_kbCaps, _isAcOnline && _kbSoftwareAllowed);
                        if (available.Length > 0) _kbActiveEffect = available[0];
                    }
                }
            }
            BacklightChanged?.Invoke();
        }

        public void SetSoftwareEffectsAllowed(bool allow)
        {
            lock (_lock)
            {
                _kbSoftwareAllowed = _isAcOnline && allow;
                if (!_kbSoftwareAllowed && _kbActiveEffect != null && _kbActiveEffect.IsSoftware)
                {
                    var hwOnly = KeyboardEffects.GetAvailableEffects(_kbCaps, false);
                    _kbActiveEffect = hwOnly.Length > 0 ? hwOnly[0] : null;
                }
            }
            BacklightChanged?.Invoke();
        }

        public void SelectEffect(KeyboardEffect effect)
        {
            if (effect == null) return;
            lock (_lock)
            {
                if (effect.IsSoftware && !_isAcOnline) return;
                _kbActiveEffect = effect;
                _kbAnimActive = true;
                _kbLightOn = true;
            }
            BacklightChanged?.Invoke();
        }

        public void SetAnimationSpeed(int speed) { lock (_lock) _kbAnimSpeed = Math.Clamp(speed, 1, 3); }
        public void SetBootEffectOverride(bool enable) { lock (_lock) _kbBootEffect = enable; }
        public void SetSleepTimeout(int totalSeconds) { lock (_lock) _kbSleepSeconds = Math.Clamp(totalSeconds, 0, 359999); }
        public void SetLightBar(bool enable, byte r, byte g, byte b, byte brightnessPercent) { lock (_lock) _lightBarEnabled = enable; }
        public void SetLogoLed(bool enable, byte r, byte g, byte b) { lock (_lock) _logoLedEnabled = enable; }
        public void SetTouchpadLed(bool enable, byte r, byte g, byte b) { lock (_lock) _touchpadLedEnabled = enable; }

        public SystemInfoSnapshot GetSystemInfo()
        {
            bool antiDust;
            bool maxQ;
            lock (_lock)
            {
                antiDust = _antiDustSupported;
                maxQ = _maxQSupported;
            }

            return new SystemInfoSnapshot
            {
                DriverWorking = true,
                DriverPackageValid = AcpiDriverInstaller.VerifyDriverPackage(out string? err),
                DriverPackageError = err,
                AcpiBridgeVersion = "1.0.0.9",
                AcpiBridge1Version = "7.0.47.0",
                CpuName = FormatSimulatedModel("Intel Core i7-13700H"),
                GpuName = FormatSimulatedModel("NVIDIA GeForce RTX 4060 Laptop GPU"),
                EcVersion = _hideSimulatedMarkers ? "1.07.09" : "1.07.09-SIM",
                Capabilities = new List<CapabilityItem>
                {
                    new() { RawKey = "SupportPowerMode", Name = "Power Profiles", IsSupported = true },
                    new() { RawKey = "FanSpeedSupport", Name = "Fan Control", IsSupported = true },
                    new() { RawKey = "CustomFanSupport", Name = "Custom Fan Curves", IsSupported = true },
                    new() { RawKey = "SupportFanOffset", Name = "Fan Offset", IsSupported = true },
                    new() { RawKey = "SupportAntiDust_Fan", Name = "Dust Cleaning", IsSupported = antiDust },
                    new() { RawKey = "SupportMaxQ", Name = "Max-Q Mode", IsSupported = maxQ },
                    new() { RawKey = "RGBKeyboard", Name = "RGB Keyboard", IsSupported = true },
                    new() { RawKey = "SupportKBLEDsleep_WMI", Name = "Keyboard Sleep Timer", IsSupported = true },
                    new() { RawKey = "BatteryChargeControl", Name = "Battery Charge Control", IsSupported = true },
                    new() { RawKey = "EnergyStar15C", Name = "Energy Star", IsSupported = true },
                    new() { RawKey = "DynamicTuning", Name = "Dynamic Tuning", IsSupported = true },
                    new() { RawKey = "SupportMSHybrid_dGPUSwicth", Name = "Hybrid Graphics Switch", IsSupported = true },
                    new() { RawKey = "WakeUpLanSupport", Name = "Wake on LAN", IsSupported = true },
                    new() { RawKey = "SupportEthernetLED", Name = "Ethernet LED", IsSupported = true },
                    new() { RawKey = "SupportUsbHubReset", Name = "USB Hub Reset", IsSupported = true },
                    new() { RawKey = "SupportLightbar", Name = "Light Bar", IsSupported = false },
                    new() { RawKey = "SupportLogoColor", Name = "Logo Lighting", IsSupported = false },
                    new() { RawKey = "SupportTpColor", Name = "Touchpad Lighting", IsSupported = false },
                    new() { RawKey = "SupportCPUOC", Name = "CPU Overclocking", IsSupported = false },
                    new() { RawKey = "SupportAllModeGPUOC", Name = "GPU Overclocking in All Modes", IsSupported = false },
                    new() { RawKey = "SupportXMP", Name = "XMP Profiles", IsSupported = false }
                }
            };
        }

        public bool IsDriverWorking() => true;

        public bool VerifyDriverPackage(out string? failureReason)
        {
            bool ok = AcpiDriverInstaller.VerifyDriverPackage(out string reason);
            failureReason = ok ? null : reason;
            return ok;
        }

        public bool InstallDriver(out bool rebootRequired, bool force = false)
        {
            rebootRequired = false;
            return true;
        }

        public bool UninstallDriver() => true;
        public void RestartComputer() { }

        public bool IsRunAtStartupEnabled()
        {
            lock (_lock) return _runAtStartup;
        }

        public bool SetRunAtStartup(bool enable)
        {
            lock (_lock) _runAtStartup = enable;
            return true;
        }

        private string FormatSimulatedModel(string model) =>
            _hideSimulatedMarkers
                ? model
                : $"{model} ({LocalizationManager.T("TraySimMode", "Simulated")})";
    }
}
