#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using OpenControlCenter.Controls;
using OpenControlCenter.Utility;
using Microsoft.Win32;
using DrawingColor = System.Drawing.Color;

namespace OpenControlCenter.Services
{
    public sealed class ClevoHardwareService : IClevoHardwareService
    {
        private const string AppRegistryKey = @"HKEY_CURRENT_USER\Software\OpenControlCenter";
        private const string SoftwareEffectsRegistryValue = "SoftwareEffects";
        private static readonly byte[] BrightnessStepValues = { 0, 64, 128, 192, 255 };

        private readonly object _cacheLock = new();
        private bool _eventsSubscribed;
        private string? _cachedCpuModel;
        private string? _cachedGpuModel;
        private string? _cachedEcVersion;
        private bool _staticCapsCached;
        private bool _energyStarSupported;
        private bool _dynamicTuningSupported;
        private bool _cpuOcSupported;
        private bool _gpuOcAllModesSupported;
        private bool _xmpSupported;
        private bool _gpuMuxSupported;
        private bool _wakeOnLanSupported;
        private bool _ethernetLedSupported;
        private bool _usbResetSupported;
        private int[]? _cachedRefreshRates;

        public bool IsSimulated => false;

        public event Action<Fan.Mode>? FanProfileChanged;
        public event Action<PowerMode.Mode>? PowerProfileChanged;
        public event Action<bool>? PowerLineChanged;
        public event Action? BacklightChanged;
        public event Action? HardwareStateChanged;

        public void InitializeHardware(bool autoInitializeEvents = true)
        {
            SubscribeStaticEvents();

            try
            {
                InsydeDriver.Init_WMI();
            }
            catch (Exception ex)
            {
                AppLogger.Log("ClevoHardwareService.InitWmi", ex);
            }

            if (autoInitializeEvents)
            {
                SystemPreferences.InitializeHardwareOnStartup();
                SystemPreferences.Initialize();
                StartupManager.EnsureConfiguredCorrectly();
            }
        }

        public void ShutdownHardware()
        {
            try
            {
                KeyboardEffects.DisableSoftwareAnimationForExit();
                SystemPreferences.Shutdown();
            }
            catch (Exception ex)
            {
                AppLogger.Log("ClevoHardwareService.ShutdownHardware", ex);
            }
        }

        private void SubscribeStaticEvents()
        {
            if (_eventsSubscribed) return;
            _eventsSubscribed = true;

            Fan.FanProfileChanged += mode =>
            {
                FanProfileChanged?.Invoke(mode);
                HardwareStateChanged?.Invoke();
            };
            SystemPreferences.FanProfileChanged += mode =>
            {
                FanProfileChanged?.Invoke(mode);
                HardwareStateChanged?.Invoke();
            };
            PowerMode.PowerProfileChanged += mode =>
            {
                PowerProfileChanged?.Invoke(mode);
                HardwareStateChanged?.Invoke();
            };
            SystemPreferences.PowerLineChanged += ac =>
            {
                PowerLineChanged?.Invoke(ac);
                HardwareStateChanged?.Invoke();
            };
            KeyboardBackLight.BacklightChanged += () =>
            {
                BacklightChanged?.Invoke();
                HardwareStateChanged?.Invoke();
            };
            Touchpad.TouchpadStateChanged += _ => HardwareStateChanged?.Invoke();
            SystemPreferences.HardwareStateChanged += () => HardwareStateChanged?.Invoke();
        }

        public FanSnapshot GetFanSnapshot()
        {
            FanStatus status = Fan.GetStatus();
            return new FanSnapshot
            {
                Mode = status.Mode,
                Offset = (byte)Math.Clamp(status.Offset, 0, 100),
                OffsetSupported = Capabilities.IsSupported("SupportFanOffset"),
                HasThirdFan = status.HasThirdFan,
                SupportedModes = new FanModeCapabilities(
                    IsAutoSupported: true,
                    IsMaxSupported: true,
                    IsAntiDustSupported: Fan.IsAntiDustSupported(),
                    IsMaxQSupported: Fan.IsMaxQSupported(),
                    IsCustomSupported: true),
                CpuFan = status.Fan_CPU,
                Gpu1Fan = status.Fan_GPU1,
                Gpu2Fan = status.Fan_GPU2
            };
        }

        public FanTelemetrySnapshot GetFanTelemetry()
        {
            FanInfo cpu = default;
            FanInfo gpu1 = default;
            FanInfo gpu2 = default;
            Fan.Read_FanSpeed(ref cpu, ref gpu1, ref gpu2);
            return new FanTelemetrySnapshot(cpu, gpu1, gpu2, Fan.HasThirdFan);
        }

        public void SetFanMode(Fan.Mode mode)
        {
            Fan.SetMode(mode);
            OsdOverlay.ShowFan(mode);
            FanProfileChanged?.Invoke(mode);
        }

        public void TriggerAntiDust()
        {
            Fan.AntiDust();
            OsdOverlay.ShowFanAntiDust();
        }

        public void ToggleAutoMaxFan() => Fan.ToggleAutoMaxFan();

        public void SetFanOffset(byte offset) => Fan.SetOffset(offset);

        public void ApplyCustomFanCurves(FanCurveData cpu, FanCurveData gpu)
        {
            FanInfo cpuInfo = FanCurveMath.ToFanInfo(cpu);
            FanInfo gpuInfo = FanCurveMath.ToFanInfo(gpu);
            Fan.SetCustomFanTable(cpuInfo, gpuInfo);
            Fan.SetMode(Fan.Mode.Custom);
            OsdOverlay.ShowFan(Fan.Mode.Custom);
            FanProfileChanged?.Invoke(Fan.Mode.Custom);
        }

        public FanCurveData GetDefaultFanCurve() => FanCurveMath.FromFanInfo(Fan.GetDefaultFanInfo());

        public PowerMode.Mode GetPowerMode() => PowerMode.GetStatus();

        public void SetPowerMode(PowerMode.Mode mode)
        {
            PowerMode.SetPowerMode(mode);
            OsdOverlay.ShowPowerMode(mode);
            PowerProfileChanged?.Invoke(mode);
        }

        public PowerMode.Mode CyclePowerMode() => PowerMode.CyclePowerMode();

        public void SetEnergyStar(bool enable)
        {
            Capabilities.SetEnergyStar15C(enable);
            SetRegistryInt("EnergyStar15C", enable ? 1 : 0);
        }

        public void SetDynamicTuning(bool enable)
        {
            Capabilities.SetDynamicTuning(enable);
            SetRegistryInt("DynamicTuning", enable ? 1 : 0);
        }

        public SystemControlSnapshot GetSystemControlSnapshot()
        {
            int[] ratesCopy;
            string cpuModel;
            string gpuModel;
            bool energyStarSupported;
            bool dynamicTuningSupported;
            bool cpuOcSupported;
            bool gpuOcAllModesSupported;
            bool xmpSupported;
            bool gpuMuxSupported;
            bool wakeOnLanSupported;
            bool ethernetLedSupported;
            bool usbResetSupported;

            lock (_cacheLock)
            {
                if (_cachedRefreshRates == null || _cachedRefreshRates.Length == 0)
                {
                    _cachedRefreshRates = DisplayControl.GetAvailableRefreshRates().ToArray();
                }
                ratesCopy = _cachedRefreshRates;
                _cachedCpuModel ??= CpuPowerControl.CpuModel;
                _cachedGpuModel ??= NvidiaPowerControl.GpuModel;

                if (!_staticCapsCached)
                {
                    _energyStarSupported = Capabilities.IsSupported("EnergyStar15C");
                    _dynamicTuningSupported = Capabilities.IsSupported("DynamicTuning");
                    _cpuOcSupported = Capabilities.IsSupported("SupportCPUOC");
                    _gpuOcAllModesSupported = Capabilities.IsSupported("SupportAllModeGPUOC");
                    _xmpSupported = Capabilities.IsSupported("SupportXMP");
                    _gpuMuxSupported = Capabilities.IsSupported("SupportMSHybrid_dGPUSwicth");
                    _wakeOnLanSupported = Capabilities.IsSupported("WakeUpLanSupport");
                    _ethernetLedSupported = Capabilities.IsSupported("SupportEthernetLED");
                    _usbResetSupported = Capabilities.IsSupported("SupportUsbHubReset");
                    _staticCapsCached = true;
                }

                cpuModel = _cachedCpuModel ?? string.Empty;
                gpuModel = _cachedGpuModel ?? string.Empty;
                energyStarSupported = _energyStarSupported;
                dynamicTuningSupported = _dynamicTuningSupported;
                cpuOcSupported = _cpuOcSupported;
                gpuOcAllModesSupported = _gpuOcAllModesSupported;
                xmpSupported = _xmpSupported;
                gpuMuxSupported = _gpuMuxSupported;
                wakeOnLanSupported = _wakeOnLanSupported;
                ethernetLedSupported = _ethernetLedSupported;
                usbResetSupported = _usbResetSupported;
            }
            int currentRate = DisplayControl.GetCurrentRefreshRate();

            int batPercent = 100;
            if (NativeMethods.GetSystemPowerStatus(out NativeMethods.SystemPowerStatus pwrStatus) && pwrStatus.BatteryLifePercent <= 100)
            {
                batPercent = pwrStatus.BatteryLifePercent;
            }

            return new SystemControlSnapshot
            {
                PowerMode = PowerMode.GetStatus(),
                EnergyStarSupported = energyStarSupported,
                EnergyStarEnabled = GetRegistryInt("EnergyStar15C", 0) != 0,
                DynamicTuningSupported = dynamicTuningSupported,
                DynamicTuningEnabled = GetRegistryInt("DynamicTuning", 0) != 0,
                BatteryCharge = BatteryControl.GetStatus(),
                BatteryTelemetry = BatteryControl.GetTelemetry(),
                BatteryPercent = batPercent,
                CpuPowerSupported = CpuPowerControl.IsSupported,
                CpuPowerOffset = CpuPowerControl.GetPowerOffset(),
                CpuModel = cpuModel,
                NvidiaPresent = NvidiaPowerControl.IsNvidiaPresent,
                GpuTgpOffset = NvidiaPowerControl.GetTgpOffset(),
                GpuModel = gpuModel,
                CpuOcSupported = cpuOcSupported,
                CpuOcEnabled = false,
                GpuOcAllModesSupported = gpuOcAllModesSupported,
                GpuOcAllModesEnabled = false,
                XmpSupported = xmpSupported,
                XmpEnabled = false,
                GpuMuxSupported = gpuMuxSupported,
                GpuMuxDiscreteOnly = GetRegistryInt("GpuMuxDiscreteOnly", 0) != 0,
                WakeOnLanSupported = wakeOnLanSupported,
                WakeOnLanEnabled = GetRegistryInt("WakeOnLan", 0) != 0,
                EthernetLedSupported = ethernetLedSupported,
                EthernetLedEnabled = GetRegistryInt("EthernetLed", 0) != 0,
                UsbResetSupported = usbResetSupported,
                CurrentRefreshRate = currentRate,
                AvailableRefreshRates = ratesCopy,
                WinKeyLocked = SystemPreferences.IsWinKeyLocked,
                SwapWinFn = SystemPreferences.IsSwapWinFn,
                SwapWinFnSupported = SystemPreferences.IsSwapWinFnSupported,
                FnLocked = SystemPreferences.IsFnLock,
                TouchpadEnabled = Touchpad.GetTouchpadState(),
                CameraEnabled = SystemPreferences.GetCameraState(),
                MicrophoneEnabled = SystemPreferences.GetMicrophoneState(),
                AirplaneModeEnabled = SystemPreferences.GetAirplaneModeState(),
                CapsLockOn = SystemPreferences.GetCapsLockState(),
                NumLockOn = SystemPreferences.GetNumLockState(),
                ScrollLockOn = SystemPreferences.GetScrollLockState()
            };
        }

        public bool SetBatteryChargeMode(BatteryChargeMode mode, int customStart = 90, int customStop = 100)
        {
            bool ok = BatteryControl.SetChargeMode(mode, customStart, customStop);
            if (ok)
            {
                HardwareStateChanged?.Invoke();
            }
            return ok;
        }

        public void SetCpuPowerOffset(int watts) => CpuPowerControl.SetPowerOffset(watts);

        public void SetGpuTgpOffset(int watts) => NvidiaPowerControl.SetTgpOffset(watts);

        public void SetGpuMuxMode(bool discreteOnly)
        {
            Capabilities.SetGpuMuxMode(discreteOnly);
            SetRegistryInt("GpuMuxDiscreteOnly", discreteOnly ? 1 : 0);
        }

        public void SetWakeOnLan(bool enable)
        {
            Capabilities.SetWakeOnLan(enable);
            SetRegistryInt("WakeOnLan", enable ? 1 : 0);
        }

        public void SetEthernetLed(bool enable)
        {
            Capabilities.SetEthernetLed(enable);
            SetRegistryInt("EthernetLed", enable ? 1 : 0);
        }

        public bool ResetUsbHub() => Capabilities.ResetUsbHub();

        public bool SetRefreshRate(int hz) => DisplayControl.SetRefreshRate(hz);

        public bool SetWinKeyLock(bool enable) => SystemPreferences.SetWinKeyLock(enable);
        public bool ToggleWinKeyLock() => SystemPreferences.ToggleWinKeyLock();
        public bool SetSwapWinFn(bool enable) => SystemPreferences.SetSwapWinFn(enable);
        public bool SetFnLock(bool enable) => SystemPreferences.SetFnLock(enable);
        public bool SetTouchpadEnabled(bool enable) => Touchpad.SetTouchpadState(enable);
        public bool ToggleTouchpad() => Touchpad.ToggleTouchpad();

        public bool SetCameraEnabled(bool enable) => SystemPreferences.SetCameraState(enable, showOsd: true);

        public bool ToggleCamera() => SystemPreferences.ToggleCamera();

        public bool SetMicrophoneEnabled(bool enable)
        {
            SystemPreferences.SetMicrophoneState(enable);
            bool actual = SystemPreferences.GetMicrophoneState();
            OsdOverlay.ShowMicrophone(actual);
            return actual;
        }

        public bool ToggleMicrophone() => SystemPreferences.ToggleMicrophone();

        public bool SetAirplaneMode(bool enable)
        {
            bool current = SystemPreferences.GetAirplaneModeState();
            return current != enable ? SystemPreferences.ToggleAirplaneMode() : current;
        }

        public void ToggleCapsLock() => SystemPreferences.ToggleCapsLock();
        public void ToggleNumLock() => SystemPreferences.ToggleNumLock();
        public void ToggleScrollLock() => SystemPreferences.ToggleScrollLock();
        public void ResetKeyboardPreferences() => SystemPreferences.ResetKeyboardPreferences();

        public void ApplyFactoryDefaults()
        {
            SystemPreferences.ApplyFactoryDefaults();
            HardwareStateChanged?.Invoke();
        }

        public void HandleSystemPowerBroadcast(bool isAcOnline)
        {
            KeyboardEffects.HandlePowerStatusChanged(isAcOnline);
            PowerLineChanged?.Invoke(isAcOnline);
            HardwareStateChanged?.Invoke();
        }

        public void CheckAndSyncFanFromHardware() => Fan.CheckAndSyncFanFromHardware();

        public KeyboardSnapshot GetKeyboardSnapshot()
        {
            KeyboardHardwareCapabilities caps = KeyboardBackLight.GetCapabilities();
            KeyboardStatus status = KeyboardBackLight.GetStatus();

            bool onBattery = KeyboardEffects.IsRunningOnBattery;
            int regSw = GetRegistryInt(SoftwareEffectsRegistryValue, caps.SupportsHardwareEffects ? 0 : 1);
            bool swAllowed = !onBattery && regSw != 0;

            int regSpeed = GetRegistryInt("KbAnimationSpeed", KeyboardEffect.CurrentAnimationSpeed);
            int speed = regSpeed >= 1 && regSpeed <= 3 ? regSpeed : 2;
            KeyboardEffect.SetCurrentAnimationSpeed(speed);

            int sleepSec = status.SleepSecond;
            int regUserSleep = GetRegistryInt("KbUserSleepTimeout", -1);
            if (regUserSleep >= 0) sleepSec = regUserSleep;

            bool animActive = GetRegistryInt("KbEffectActive", status.Effect != null ? 1 : 0) != 0 && status.Effect != null;

            DrawingColor z0 = KeyboardBackLight.GetZoneColour(0);
            DrawingColor z1 = KeyboardBackLight.GetZoneColour(1);
            DrawingColor z2 = KeyboardBackLight.GetZoneColour(2);
            bool perZone = KeyboardBackLight.IsPerZoneColorActive();

            ClevoRgbColor? liveColor = null;
            byte? liveBrightness = null;
            if (status.LightState && animActive && status.Effect != null)
            {
                int durationMs = SpeedToDurationMs(speed);
                if (KeyboardEffectPreviewSampler.TryComputeEffectColor(
                    new EffectSampleRequest(
                        status.Effect.Id,
                        durationMs,
                        Environment.TickCount64,
                        new ClevoRgbColor(status.BackLight.R, status.BackLight.G, status.BackLight.B),
                        status.BackLight.A),
                    out EffectSampleResult sample))
                {
                    liveColor = sample.Color;
                    liveBrightness = sample.Brightness;
                }
            }

            return new KeyboardSnapshot
            {
                Capabilities = caps,
                LightOn = status.LightState,
                BrightnessStep = KeyboardBackLight.BrightnessToStep(status.BackLight.A, status.LightState),
                RawBrightness = status.BackLight.A,
                StaticColor = new ClevoRgbColor(status.BackLight.R, status.BackLight.G, status.BackLight.B),
                Zones = new KeyboardZoneColors(
                    new ClevoRgbColor(status.BackLight.R, status.BackLight.G, status.BackLight.B),
                    new ClevoRgbColor(z0.R, z0.G, z0.B),
                    new ClevoRgbColor(z1.R, z1.G, z1.B),
                    new ClevoRgbColor(z2.R, z2.G, z2.B),
                    perZone),
                AnimationActive = animActive,
                SoftwareEffectsAllowed = swAllowed,
                IsRunningOnBattery = onBattery,
                AnimationSpeed = speed,
                ActiveEffect = status.Effect,
                AvailableEffects = KeyboardEffects.GetAvailableEffects(caps, swAllowed),
                LiveEffectColor = liveColor,
                LiveEffectBrightness = liveBrightness,
                BootEffectOverride = status.BootEffect,
                SleepTimeoutSeconds = sleepSec,
                SleepTimerSupported = Capabilities.IsSupported("SupportKBLEDsleep_WMI"),
                LightBarSupported = caps.SupportsLightBar || IteHidController.IsLightBarPresent || Capabilities.IsSupported("SupportLightbar"),
                LightBarEnabled = GetRegistryInt("KbLightBarEnabled", 0) != 0,
                LogoLedSupported = Capabilities.IsSupported("SupportLogoColor"),
                LogoLedEnabled = GetRegistryInt("KbLogoLedEnabled", 0) != 0,
                TouchpadLedSupported = Capabilities.IsSupported("SupportTpColor"),
                TouchpadLedEnabled = GetRegistryInt("KbTouchpadLedEnabled", 0) != 0
            };
        }

        public void SetBacklightOn(bool on)
        {
            if (on)
            {
                KeyboardBackLight.TurnOn();
                byte bri = KeyboardBackLight.GetCurrentTargetBrightness();
                KeyboardBackLight.SetBrightness(bri);
            }
            else
            {
                KeyboardEffect.StopAllSoftwareEffects();
                KeyboardBackLight.TurnSleepTimerOff(updateRegistry: false);
                RestoreSleepTimerFromRegistry();
                KeyboardBackLight.TurnOff();
            }
        }

        public void SetBrightnessStep(int step)
        {
            int clamped = Math.Max(0, Math.Min(4, step));
            if (clamped == 0)
            {
                SetBacklightOn(false);
                return;
            }

            byte raw = BrightnessStepValues[clamped];
            KeyboardBackLight.TurnOn(raw);
            KeyboardBackLight.SetBrightness(raw);
            if (!KeyboardEffect.IsAnySoftwareEffectRunning() && KeyboardBackLight.GetCapabilities().SupportsRgb)
            {
                KeyboardBackLight.ApplyCurrentStaticColorsRealtime();
                KeyboardBackLight.SetBrightnessRealtime(raw);
            }
        }

        public void SetStaticColor(byte r, byte g, byte b, int zoneIndex = -1, bool persist = true)
        {
            if (persist)
            {
                if (zoneIndex >= 0 && zoneIndex <= 2 && KeyboardBackLight.GetCapabilities().SupportsMultiZone)
                {
                    KeyboardBackLight.SetZoneColour(zoneIndex, r, g, b);
                }
                else
                {
                    KeyboardBackLight.SetColour(r, g, b);
                }

                if (KeyboardEffects.IsUserColoredSoftwareEffectRunning() && KeyboardBackLight.GetCapabilities().SupportsRgb)
                {
                    KeyboardEffects.RefreshUserBaseColor();
                    KeyboardBackLight.ApplyCurrentStaticColorsRealtime();
                }
            }
            else
            {
                if (zoneIndex >= 0 && zoneIndex <= 2 && KeyboardBackLight.GetCapabilities().SupportsMultiZone)
                {
                    KeyboardBackLight.SetZoneColourRealtime(zoneIndex, r, g, b);
                }
                else
                {
                    KeyboardBackLight.SetColourRealtime(r, g, b);
                }
            }
        }

        public void SetAnimationActive(bool active)
        {
            if (!active)
            {
                KeyboardEffect.StopAllSoftwareEffects();
                KeyboardStatus status = KeyboardBackLight.GetStatus();
                status.Effect?.Timer?.Stop();

                RestoreSleepTimerFromRegistry();
                if (!KeyboardEffects.IsRunningOnBattery)
                {
                    SaveActiveEffect(null, false);
                }

                KeyboardBackLight.ResetToCustomMode(restoreStaticColors: true);
                return;
            }

            KeyboardStatus current = KeyboardBackLight.GetStatus();
            KeyboardHardwareCapabilities caps = KeyboardBackLight.GetCapabilities();
            if (!current.LightState)
            {
                KeyboardBackLight.TurnOn();
            }

            if (!caps.SupportsHardwareEffects && !KeyboardEffects.IsRunningOnBattery)
            {
                SetRegistryInt(SoftwareEffectsRegistryValue, 1);
            }

            int defaultSw = caps.SupportsHardwareEffects ? 0 : 1;
            bool swAllowed = !KeyboardEffects.IsRunningOnBattery && GetRegistryInt(SoftwareEffectsRegistryValue, defaultSw) != 0;
            KeyboardEffect[] available = KeyboardEffects.GetAvailableEffects(caps, swAllowed);
            KeyboardEffect? effect = current.Effect ?? (available.Length > 0 ? available[0] : null);
            if (effect != null)
            {
                SelectEffect(effect);
            }
        }

        public void SetSoftwareEffectsAllowed(bool allow)
        {
            if (KeyboardEffects.IsRunningOnBattery)
            {
                SetRegistryInt(SoftwareEffectsRegistryValue, 0);
                KeyboardEffect.StopAllSoftwareEffects();
                BacklightChanged?.Invoke();
                return;
            }

            SetRegistryInt(SoftwareEffectsRegistryValue, allow ? 1 : 0);
            if (!allow)
            {
                KeyboardEffect? running = KeyboardEffect.FindSoftwareEffect();
                if (running != null && KeyboardEffect.IsAnySoftwareEffectRunning())
                {
                    SetAnimationActive(false);
                }
            }
            BacklightChanged?.Invoke();
        }

        public void SelectEffect(KeyboardEffect effect)
        {
            if (effect == null) return;
            if (effect.IsSoftware && KeyboardEffects.IsRunningOnBattery)
            {
                KeyboardEffect.StopAllSoftwareEffects();
                RestoreSleepTimerFromRegistry();
                return;
            }

            byte targetBrightness = KeyboardBackLight.GetCurrentTargetBrightness();
            KeyboardEffects.SetDuration(SpeedToDurationMs(KeyboardEffect.CurrentAnimationSpeed));
            KeyboardEffects.SetMaxBrightness(targetBrightness);

            KeyboardHardwareCapabilities caps = KeyboardBackLight.GetCapabilities();
            if (effect.IsSoftware)
            {
                // Exit any firmware hardware animation cleanly before starting the software timer loop.
                KeyboardBackLight.ResetToCustomMode(restoreStaticColors: false);
            }

            if (caps.SupportsRgb)
            {
                if (effect.UsesUserColor)
                {
                    KeyboardBackLight.ApplyCurrentStaticColorsRealtime();
                    KeyboardEffects.RefreshUserBaseColor();
                }
                else if (effect.IsSoftware)
                {
                    // Start palette-cycling software effects from stop #0 (#FF0000) to match preview phase.
                    KeyboardBackLight.SetColourRealtime(255, 0, 0);
                }
            }

            KeyboardBackLight.TurnOn(targetBrightness);
            KeyboardBackLight.TurnSleepTimerOff(updateRegistry: false);
            effect.SetEffect();
            SaveActiveEffect(effect, true);
            BacklightChanged?.Invoke();
        }

        public void SetAnimationSpeed(int speed)
        {
            int clamped = Math.Max(1, Math.Min(3, speed));
            KeyboardEffect.SetCurrentAnimationSpeed(clamped);
            SetRegistryInt("KbAnimationSpeed", clamped);
            Capabilities.SetKeyboardAnimationSpeed(clamped);
            KeyboardEffects.SetDuration(SpeedToDurationMs(clamped));

            KeyboardStatus status = KeyboardBackLight.GetStatus();
            if (status.Effect != null && status.Effect.IsIteHardwareEffect && IteHidController.IsDevicePresent)
            {
                IteHidController.SetHardwareAnimation(
                    status.Effect.IteAnimMode,
                    KeyboardEffect.GetIteSpeedByte(),
                    IteHidController.ScaleBrightness(KeyboardBackLight.GetCurrentTargetBrightness()),
                    status.Effect.IteBehaviour);
            }
        }

        public void SetBootEffectOverride(bool enable) => KeyboardBackLight.OverrideBootEffect(enable);

        public void SetSleepTimeout(int totalSeconds)
        {
            int clamped = Math.Max(0, Math.Min(359999, totalSeconds));
            if (clamped == 0)
            {
                KeyboardBackLight.TurnSleepTimerOff(updateRegistry: true);
            }
            else
            {
                KeyboardBackLight.SetSleepTimer(clamped);
            }
        }

        public void SetLightBar(bool enable, byte r, byte g, byte b, byte brightnessPercent)
        {
            SetRegistryInt("KbLightBarEnabled", enable ? 1 : 0);
            if (enable)
            {
                KeyboardBackLight.SetLightBarColor(r, g, b, brightnessPercent);
            }
            else
            {
                KeyboardBackLight.SetLightBarOff();
            }
        }

        public void SetLogoLed(bool enable, byte r, byte g, byte b)
        {
            SetRegistryInt("KbLogoLedEnabled", enable ? 1 : 0);
            KeyboardBackLight.SetLogoLed(enable, DrawingColor.FromArgb(255, r, g, b));
        }

        public void SetTouchpadLed(bool enable, byte r, byte g, byte b)
        {
            SetRegistryInt("KbTouchpadLedEnabled", enable ? 1 : 0);
            KeyboardBackLight.SetTouchpadLed(enable, DrawingColor.FromArgb(255, r, g, b));
        }

        public SystemInfoSnapshot GetSystemInfo()
        {
            bool pkgValid = AcpiDriverInstaller.VerifyDriverPackage(out string pkgErr);
            bool working = AcpiDriverInstaller.IsDriverWorking();
            AcpiDriverInstaller.GetInstalledDriverVersions(out string? acpiBridgeVersion, out string? acpiBridge1Version);

            string cpuName;
            string gpuName;
            string ecVersion;
            lock (_cacheLock)
            {
                if (_cachedCpuModel == null)
                {
                    HardwareDetector.DetectCpu(out string detectedCpu);
                    _cachedCpuModel = detectedCpu;
                }
                if (_cachedGpuModel == null)
                {
                    HardwareDetector.DetectGpu(out string detectedGpu);
                    _cachedGpuModel = detectedGpu;
                }
                if (_cachedEcVersion == null)
                {
                    try
                    {
                        string? raw = working ? InsydeDriver.GetECVersion() : null;
                        _cachedEcVersion = string.IsNullOrWhiteSpace(raw) ? "--" : raw;
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Log("ClevoHardwareService.GetECVersion", ex);
                        _cachedEcVersion = "--";
                    }
                }
                cpuName = _cachedCpuModel ?? string.Empty;
                gpuName = _cachedGpuModel ?? string.Empty;
                ecVersion = _cachedEcVersion ?? "--";
            }

            IReadOnlyList<CapabilityItem> caps;
            try
            {
                caps = working ? Capabilities.Check() : Array.Empty<CapabilityItem>();
            }
            catch (Exception ex)
            {
                AppLogger.Log("ClevoHardwareService.CapabilitiesCheck", ex);
                caps = Array.Empty<CapabilityItem>();
            }

            return new SystemInfoSnapshot
            {
                DriverWorking = working,
                DriverPackageValid = pkgValid,
                DriverPackageError = pkgErr,
                AcpiBridgeVersion = acpiBridgeVersion,
                AcpiBridge1Version = acpiBridge1Version,
                CpuName = cpuName,
                GpuName = gpuName,
                EcVersion = ecVersion,
                Capabilities = caps
            };
        }

        public bool IsDriverWorking() => AcpiDriverInstaller.IsDriverWorking();

        public bool VerifyDriverPackage(out string? failureReason)
        {
            bool ok = AcpiDriverInstaller.VerifyDriverPackage(out string reason);
            failureReason = ok ? null : reason;
            return ok;
        }

        public bool InstallDriver(out bool rebootRequired, bool force = false)
        {
            bool ok = AcpiDriverInstaller.InstallDriver(out rebootRequired, force);
            if (ok)
            {
                lock (_cacheLock)
                {
                    _staticCapsCached = false;
                    _cachedEcVersion = null;
                }
                Capabilities.InvalidateCache();
                HardwareStateChanged?.Invoke();
            }
            return ok;
        }

        public bool UninstallDriver()
        {
            bool ok = AcpiDriverInstaller.UninstallDriver();
            if (ok)
            {
                lock (_cacheLock)
                {
                    _staticCapsCached = false;
                    _cachedEcVersion = null;
                }
                Capabilities.InvalidateCache();
                try
                {
                    Registry.CurrentUser.OpenSubKey(@"Software\OpenControlCenter", true)?.DeleteValue("DefaultsApplied", false);
                }
                catch (Exception ex)
                {
                    AppLogger.Log("ClevoHardwareService.UninstallDriver.Registry", ex);
                }
                HardwareStateChanged?.Invoke();
            }
            return ok;
        }

        public void RestartComputer() => AcpiDriverInstaller.RestartComputer();

        public bool IsRunAtStartupEnabled() => StartupManager.IsRunAtStartupEnabled();

        public bool SetRunAtStartup(bool enable) => StartupManager.SetRunAtStartup(enable);

        private static void RestoreSleepTimerFromRegistry()
        {
            int seconds = GetRegistryInt("KbUserSleepTimeout", -1);
            if (seconds < 0)
            {
                seconds = GetRegistryInt("KbSleepTimer", 30);
            }
            if (seconds > 0)
            {
                KeyboardBackLight.SetSleepTimer(seconds);
            }
        }

        private static void SaveActiveEffect(KeyboardEffect? effect, bool active)
        {
            try
            {
                Registry.SetValue(AppRegistryKey, "KbEffectActive", active ? 1 : 0, RegistryValueKind.DWord);
                if (effect != null)
                {
                    Registry.SetValue(AppRegistryKey, "KbEffectId", effect.Id, RegistryValueKind.DWord);
                    Registry.SetValue(AppRegistryKey, "KbEffectUniqId", (int)effect.UniqId, RegistryValueKind.DWord);
                    Registry.SetValue(AppRegistryKey, "KbEffectName", effect.Name ?? string.Empty);
                    Registry.SetValue(AppRegistryKey, "KbEffectIsSoftware", effect.IsSoftware ? 1 : 0, RegistryValueKind.DWord);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("ClevoHardwareService.SaveActiveEffect", ex);
            }
        }

        private static int SpeedToDurationMs(int speed) => speed switch
        {
            1 => 5000,
            3 => 1000,
            _ => 2500
        };

        private static int GetRegistryInt(string name, int fallback)
        {
            try
            {
                object? val = Registry.GetValue(AppRegistryKey, name, null);
                if (val != null)
                {
                    return Convert.ToInt32(val, CultureInfo.InvariantCulture);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("ClevoHardwareService.GetRegistryInt", ex);
            }
            return fallback;
        }

        private static void SetRegistryInt(string name, int value)
        {
            try
            {
                Registry.SetValue(AppRegistryKey, name, value, RegistryValueKind.DWord);
            }
            catch (Exception ex)
            {
                AppLogger.Log("ClevoHardwareService.SetRegistryInt", ex);
            }
        }
    }
}
