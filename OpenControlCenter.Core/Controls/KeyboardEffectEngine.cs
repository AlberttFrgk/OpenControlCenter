#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using OpenControlCenter.Services;
using OpenControlCenter.Utility;

namespace OpenControlCenter.Controls
{
    internal static class KeyboardEffects
    {
        private const string AppRegistryKey = @"HKEY_CURRENT_USER\Software\OpenControlCenter";

        private static readonly object _clockLock = new object();
        private static readonly object _tickLock = new object();
        private static int _duration = 1000;
        private static double _accumulatedUnits;
        private static double _lastClockMs = MonotonicClock.NowMs();
        private static int _maxBrightness = 255;

        private static ClevoRgbColor _cachedUserColor = new(0, 0, 255);
        private static ClevoRgbColor _lastLeft;
        private static ClevoRgbColor _lastCenter;
        private static ClevoRgbColor _lastRight;
        private static int _lastBrightness = -1;
        private static int _lastPaletteIndex = -1;
        private static bool _hasWrittenFrame;

        public static int Duration => Volatile.Read(ref _duration);
        public static byte MaxBrightness => (byte)Volatile.Read(ref _maxBrightness);
        public static void SetMaxBrightness(byte value) => Volatile.Write(ref _maxBrightness, value);

        public static void SetDuration(int durationMs)
        {
            int clamped = Math.Max(100, durationMs);
            lock (_clockLock)
            {
                AdvanceUnitsLocked(MonotonicClock.NowMs());
                Volatile.Write(ref _duration, clamped);
            }
        }

        // Hardware DCHU / ITE effects
        public static readonly KeyboardEffect Breath = new()
        {
            Name = "Breath",
            UniqId = 0x10,
            HardwareCommandCode = 0x1002A000u,
            Id = 2,
            IteAnimMode = 0x02,
            UsesUserColor = true,
            Pattern = KeyboardEffectPattern.HardwareBreath
        };

        public static readonly KeyboardEffect Cycle = new()
        {
            Name = "Cycle",
            UniqId = 0x33,
            HardwareCommandCode = 0x33010000u,
            Id = 3,
            Pattern = KeyboardEffectPattern.HardwareCycle
        };

        public static readonly KeyboardEffect Wave = new()
        {
            Name = "Wave",
            UniqId = 0xB0,
            HardwareCommandCode = 0xB0000000u,
            Id = 4,
            IteAnimMode = 0x03,
            IteBehaviour = 0x01,
            RequiresMultiZone = true,
            Pattern = KeyboardEffectPattern.HardwareWave
        };

        public static readonly KeyboardEffect Dance = new()
        {
            Name = "Dance",
            UniqId = 0x80,
            HardwareCommandCode = 0x80000000u,
            Id = 5,
            Pattern = KeyboardEffectPattern.HardwareDance
        };

        public static readonly KeyboardEffect Tempo = new()
        {
            Name = "Tempo",
            UniqId = 0x90,
            HardwareCommandCode = 0x90000000u,
            Id = 6,
            Pattern = KeyboardEffectPattern.HardwareTempo
        };

        public static readonly KeyboardEffect Flash = new()
        {
            Name = "Flash",
            UniqId = 0xA0,
            HardwareCommandCode = 0xA0000000u,
            Id = 7,
            Pattern = KeyboardEffectPattern.HardwareFlash
        };

        public static readonly KeyboardEffect RandomColor = new()
        {
            Name = "Random Color",
            UniqId = 0x70,
            HardwareCommandCode = 0x70000000u,
            Id = 25,
            Pattern = KeyboardEffectPattern.HardwareRandom
        };

        // ITE 8291 multi-directional wave (tuxedo-drivers ite_8291.c)
        public static readonly KeyboardEffect WaveLeftRight = new()
        {
            Name = "Wave: Left to Right",
            UniqId = 0xB0,
            HardwareCommandCode = 0xB0000000u,
            Id = 4,
            IteAnimMode = 0x03,
            IteBehaviour = 0x01,
            RequiresMultiZone = true,
            Pattern = KeyboardEffectPattern.IteWaveLeftRight
        };

        public static readonly KeyboardEffect WaveRightLeft = new()
        {
            Name = "Wave: Right to Left",
            UniqId = 0xB0,
            HardwareCommandCode = 0xB0000000u,
            Id = 11,
            IteAnimMode = 0x03,
            IteBehaviour = 0x02,
            RequiresMultiZone = true,
            Pattern = KeyboardEffectPattern.IteWaveRightLeft
        };

        public static readonly KeyboardEffect WaveBottomTop = new()
        {
            Name = "Wave: Bottom to Top",
            UniqId = 0xB0,
            HardwareCommandCode = 0xB0000000u,
            Id = 12,
            IteAnimMode = 0x03,
            IteBehaviour = 0x03,
            RequiresMultiZone = true,
            Pattern = KeyboardEffectPattern.IteWaveBottomTop
        };

        public static readonly KeyboardEffect WaveTopBottom = new()
        {
            Name = "Wave: Top to Bottom",
            UniqId = 0xB0,
            HardwareCommandCode = 0xB0000000u,
            Id = 13,
            IteAnimMode = 0x03,
            IteBehaviour = 0x04,
            RequiresMultiZone = true,
            Pattern = KeyboardEffectPattern.IteWaveTopBottom
        };

        // ITE 8291 interactive and hardware engine modes (USB HID only — never send DCHU CMD 103 fallback)
        public static readonly KeyboardEffect Reactive = new() { Name = "Reactive (Key Press)", Id = 14, IteAnimMode = 0x04, Pattern = KeyboardEffectPattern.IteReactive };
        public static readonly KeyboardEffect Ripple = new() { Name = "Ripple (Key Waves)", Id = 15, IteAnimMode = 0x06, Pattern = KeyboardEffectPattern.IteRipple };
        public static readonly KeyboardEffect Rainbow = new() { Name = "Rainbow Wave", Id = 16, IteAnimMode = 0x05, RequiresMultiZone = true, Pattern = KeyboardEffectPattern.IteRainbow };
        public static readonly KeyboardEffect Marquee = new() { Name = "Marquee", Id = 17, IteAnimMode = 0x09, RequiresMultiZone = true, Pattern = KeyboardEffectPattern.IteMarquee };
        public static readonly KeyboardEffect Raindrop = new() { Name = "Raindrop", Id = 18, IteAnimMode = 0x0A, RequiresMultiZone = true, Pattern = KeyboardEffectPattern.IteRaindrop };
        public static readonly KeyboardEffect Aurora = new() { Name = "Aurora", Id = 19, IteAnimMode = 0x0E, RequiresMultiZone = true, Pattern = KeyboardEffectPattern.IteAurora };
        public static readonly KeyboardEffect Spark = new() { Name = "Spark", Id = 20, IteAnimMode = 0x11, RequiresMultiZone = true, Pattern = KeyboardEffectPattern.IteSpark };

        // Software timer effects
        public static readonly KeyboardEffect SoftwareBreath = CreateSoftwareEffect(
            id: 8,
            name: "Breath",
            pattern: KeyboardEffectPattern.SoftwareBreath,
            intervalMs: 25,
            usesUserColor: true,
            usesPwm: true);

        public static readonly KeyboardEffect SoftwareCycle = CreateSoftwareEffect(
            id: 9,
            name: "Cycle",
            pattern: KeyboardEffectPattern.SoftwareCycle,
            intervalMs: 33);

        public static readonly KeyboardEffect SoftwareBreathColor = CreateSoftwareEffect(
            id: 10,
            name: "Colorful Breath",
            pattern: KeyboardEffectPattern.SoftwareColorfulBreath,
            intervalMs: 25,
            usesPwm: true);

        public static readonly KeyboardEffect SoftwareHeartbeat = CreateSoftwareEffect(
            id: 21,
            name: "Heartbeat",
            pattern: KeyboardEffectPattern.SoftwareHeartbeat,
            intervalMs: 25,
            usesUserColor: true,
            usesPwm: true);

        public static readonly KeyboardEffect SoftwarePulsatingBlink = CreateSoftwareEffect(
            id: 22,
            name: "Pulsating Blink",
            pattern: KeyboardEffectPattern.SoftwarePulsatingBlink,
            intervalMs: 25,
            usesPwm: true);

        public static readonly KeyboardEffect SoftwareColorWave = CreateSoftwareEffect(
            id: 23,
            name: "Color Wave",
            pattern: KeyboardEffectPattern.SoftwareColorWave,
            intervalMs: 33,
            requiresMultiZone: true);

        public static readonly KeyboardEffect SoftwareColorShift = CreateSoftwareEffect(
            id: 24,
            name: "Color Shift",
            pattern: KeyboardEffectPattern.SoftwareColorShift,
            intervalMs: 33,
            requiresMultiZone: true);

        public static readonly KeyboardEffect[] Effects =
        {
            Breath, Cycle, Wave, Dance, Tempo, Flash, RandomColor,
            WaveLeftRight, WaveRightLeft, WaveBottomTop, WaveTopBottom,
            Reactive, Ripple, Rainbow, Marquee, Raindrop, Aurora, Spark,
            SoftwareBreath, SoftwareCycle, SoftwareBreathColor,
            SoftwareHeartbeat, SoftwarePulsatingBlink, SoftwareColorWave, SoftwareColorShift
        };

        private static KeyboardEffect CreateSoftwareEffect(
            int id,
            string name,
            KeyboardEffectPattern pattern,
            int intervalMs,
            bool usesUserColor = false,
            bool usesPwm = false,
            bool requiresMultiZone = false)
        {
            KeyboardEffect? created = null;
            created = new KeyboardEffect
            {
                Id = id,
                Name = name,
                Pattern = pattern,
                Milliseconds = intervalMs,
                UsesUserColor = usesUserColor,
                UsesPwmBrightnessModulation = usesPwm,
                RequiresMultiZone = requiresMultiZone,
                Func = (_, _) =>
                {
                    if (created != null)
                    {
                        RunSoftwareEffectTick(created);
                    }
                }
            };
            return created;
        }

        public static KeyboardEffect[] GetAvailableEffects(KeyboardHardwareCapabilities? caps, bool allowSoftwareEffects = false)
        {
            if (caps == null) return Effects;

            var list = new List<KeyboardEffect>();
            AppendHardwareEffects(list, caps);
            if (allowSoftwareEffects && caps.SupportsBacklight)
            {
                AppendSoftwareEffects(list, caps);
            }

            return list.ToArray();
        }

        private static void AppendHardwareEffects(List<KeyboardEffect> list, KeyboardHardwareCapabilities caps)
        {
            if (!caps.SupportsHardwareEffects)
            {
                return;
            }

            list.Add(Breath);
            list.Add(Cycle);

            if (caps.SupportsMultiZone)
            {
                if (caps.SupportsIteDirectHid)
                {
                    list.Add(WaveLeftRight);
                    list.Add(WaveRightLeft);
                    list.Add(WaveBottomTop);
                    list.Add(WaveTopBottom);
                }
                else
                {
                    list.Add(Wave);
                }
            }

            list.Add(Dance);
            list.Add(Tempo);
            list.Add(Flash);
            list.Add(RandomColor);

            if (caps.SupportsIteDirectHid)
            {
                list.Add(Reactive);
                list.Add(Ripple);
                list.Add(Rainbow);
                list.Add(Marquee);
                list.Add(Raindrop);
                list.Add(Aurora);
                list.Add(Spark);
            }
        }

        private static void AppendSoftwareEffects(List<KeyboardEffect> list, KeyboardHardwareCapabilities caps)
        {
            if (!caps.SupportsHardwareEffects)
            {
                list.Add(SoftwareBreath);
            }

            list.Add(SoftwareHeartbeat);

            if (!caps.SupportsRgb)
            {
                return;
            }

            if (!caps.SupportsHardwareEffects)
            {
                list.Add(SoftwareCycle);
            }

            list.Add(SoftwareBreathColor);
            list.Add(SoftwarePulsatingBlink);

            if (caps.SupportsMultiZone)
            {
                list.Add(SoftwareColorWave);
                list.Add(SoftwareColorShift);
            }
        }

        public static bool IsAnySoftwareEffectActive()
        {
            try
            {
                if (KeyboardEffect.IsAnySoftwareEffectRunning())
                {
                    return true;
                }

                object? regActive = Microsoft.Win32.Registry.GetValue(AppRegistryKey, "KbEffectActive", null);
                object? regSoft = Microsoft.Win32.Registry.GetValue(AppRegistryKey, "KbEffectIsSoftware", null);
                if (regActive is int a && a == 1 && regSoft is int s && s == 1)
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("KeyboardEffects.IsAnySoftwareEffectActive", ex);
            }
            return false;
        }

        public static bool IsRunningOnBattery => !NativeMethods.IsAcLineOnline(defaultIfUnknown: true);

        public static KeyboardEffect? SavedBatterySoftwareEffect { get; set; }

        private static void RestoreStaticLightingAndSleepTimer()
        {
            KeyboardStatus status = KeyboardBackLight.GetStatus();
            if (status.LightState)
            {
                KeyboardBackLight.TurnOn();
                byte bri = status.BackLight.A > 0 ? status.BackLight.A : (byte)255;
                SetMaxBrightness(bri);
                KeyboardBackLight.ResetToCustomMode(restoreStaticColors: true);
                KeyboardBackLight.SetBrightnessRealtime(bri);
            }
            else
            {
                KeyboardBackLight.TurnOff();
            }

            int sleepSec = 30;
            object? regUserSleep = Microsoft.Win32.Registry.GetValue(AppRegistryKey, "KbUserSleepTimeout", null);
            if (regUserSleep is int us && us > 0)
            {
                sleepSec = us;
            }
            KeyboardBackLight.SetSleepTimer(sleepSec);
        }

        public static void DisableSoftwareAnimationForExit()
        {
            try
            {
                bool wasSoftwareRunning = KeyboardEffect.IsAnySoftwareEffectRunning();
                KeyboardEffect.StopAllSoftwareEffects();
                if (wasSoftwareRunning)
                {
                    RestoreStaticLightingAndSleepTimer();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("KeyboardEffects.DisableSoftwareAnimationForExit", ex);
            }
        }

        public static void HandlePowerStatusChanged(bool isAcOnline)
        {
            try
            {
                if (!isAcOnline)
                {
                    PauseSoftwareEffectsForBattery();
                }
                else
                {
                    ResumeSoftwareEffectsOnAc();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("KeyboardEffects.HandlePowerStatusChanged", ex);
            }
        }

        private static void PauseSoftwareEffectsForBattery()
        {
            if (!IsAnySoftwareEffectActive())
            {
                return;
            }

            KeyboardEffect? runningEffect = KeyboardEffect.FindSoftwareEffect();
            if (runningEffect == null)
            {
                object? regId = Microsoft.Win32.Registry.GetValue(AppRegistryKey, "KbEffectId", null);
                if (regId is int idVal)
                {
                    runningEffect = KeyboardEffect.LookUpEffectById(idVal);
                }
            }

            if (runningEffect != null && runningEffect.IsSoftware)
            {
                SavedBatterySoftwareEffect = runningEffect;
            }

            KeyboardEffect.StopAllSoftwareEffects();
            RestoreStaticLightingAndSleepTimer();
        }

        private static void ResumeSoftwareEffectsOnAc()
        {
            KeyboardEffect? effectToResume = SavedBatterySoftwareEffect;
            SavedBatterySoftwareEffect = null;

            if (effectToResume == null)
            {
                effectToResume = LoadSavedSoftwareEffectFromRegistry();
            }

            if (effectToResume != null && effectToResume.IsSoftware)
            {
                KeyboardBackLight.TurnSleepTimerOff(updateRegistry: false);
                UiDispatcher.Post(() => effectToResume.SetEffect());
            }
        }

        private static KeyboardEffect? LoadSavedSoftwareEffectFromRegistry()
        {
            object? regActive = Microsoft.Win32.Registry.GetValue(AppRegistryKey, "KbEffectActive", null);
            object? regLight = Microsoft.Win32.Registry.GetValue(AppRegistryKey, "KbLightState", null);
            bool lightOn = !(regLight is int l && l == 0);
            if (!(regActive is int a && a == 1 && lightOn))
            {
                return null;
            }

            object? regId = Microsoft.Win32.Registry.GetValue(AppRegistryKey, "KbEffectId", null);
            if (!(regId is int idVal))
            {
                return null;
            }

            object? regUniq = Microsoft.Win32.Registry.GetValue(AppRegistryKey, "KbEffectUniqId", null);
            object? regName = Microsoft.Win32.Registry.GetValue(AppRegistryKey, "KbEffectName", null);
            byte uniqVal = regUniq is int u ? (byte)u : (byte)0;
            KeyboardEffect? savedEffect = KeyboardEffect.LookUpEffect(idVal, uniqVal, regName as string);
            return savedEffect != null && savedEffect.IsSoftware ? savedEffect : null;
        }

        public static bool IsPwmModulatedSoftwareEffectRunning() =>
            KeyboardEffect.FindSoftwareEffect()?.UsesPwmBrightnessModulation == true;

        public static bool IsBreathingSoftwareEffectRunning() => IsPwmModulatedSoftwareEffectRunning();

        public static bool IsUserColoredSoftwareEffectRunning() =>
            KeyboardEffect.FindSoftwareEffect()?.UsesUserColor == true;

        public static void RefreshUserBaseColor()
        {
            try
            {
                Color c = KeyboardBackLight.GetStatus().BackLight;
                lock (_clockLock)
                {
                    _cachedUserColor = new ClevoRgbColor(c.R, c.G, c.B);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("KeyboardEffects.RefreshUserBaseColor", ex);
            }
        }

        public static void ResetTime(double initialUnits = 0.0)
        {
            lock (_clockLock)
            {
                _accumulatedUnits = initialUnits;
                _lastClockMs = MonotonicClock.NowMs();
                _lastBrightness = -1;
                _lastPaletteIndex = -1;
                _hasWrittenFrame = false;
            }
        }

        public static void StartSoftwareEffect(KeyboardEffect effect)
        {
            if (effect == null)
            {
                return;
            }

            bool startAtPeak = effect.Pattern == KeyboardEffectPattern.SoftwareBreath ||
                               effect.Pattern == KeyboardEffectPattern.SoftwareColorfulBreath;
            ResetTime(startAtPeak ? 1.0 : 0.0);
            RefreshUserBaseColor();
            effect.Timer?.Start();
        }

        internal static double GetCurrentLiveElapsedMs(int referenceDurationMs)
        {
            double refDur = Math.Max(100, referenceDurationMs);
            lock (_clockLock)
            {
                AdvanceUnitsLocked(MonotonicClock.NowMs());
                return _accumulatedUnits * refDur;
            }
        }

        private static void AdvanceUnitsLocked(double nowMs)
        {
            double deltaMs = nowMs - _lastClockMs;
            _lastClockMs = nowMs;
            if (deltaMs > 0.0)
            {
                _accumulatedUnits += deltaMs / Math.Max(100, Volatile.Read(ref _duration));
            }
        }

        private static void RunSoftwareEffectTick(KeyboardEffect effect)
        {
            if (IsRunningOnBattery)
            {
                return;
            }

            if (!Monitor.TryEnter(_tickLock))
            {
                return;
            }

            try
            {
                int dur;
                double elapsedMs;
                ClevoRgbColor userColor;
                lock (_clockLock)
                {
                    AdvanceUnitsLocked(MonotonicClock.NowMs());
                    dur = Math.Max(100, Volatile.Read(ref _duration));
                    elapsedMs = _accumulatedUnits * dur;
                    userColor = _cachedUserColor;
                }

                if (KeyboardEffectPatterns.TrySample(effect.Pattern, dur, elapsedMs, userColor, MaxBrightness, out EffectFrameSample frame))
                {
                    WriteFrameToHardware(effect, in frame);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("KeyboardEffects.RunSoftwareEffectTick", ex);
            }
            finally
            {
                Monitor.Exit(_tickLock);
            }
        }

        private static void WriteFrameToHardware(KeyboardEffect effect, in EffectFrameSample frame)
        {
            if (frame.UsesPwmBrightness)
            {
                WritePwmFrame(effect, in frame);
            }
            else
            {
                WriteRgbFrame(in frame);
            }
        }

        private static void WritePwmFrame(KeyboardEffect effect, in EffectFrameSample frame)
        {
            byte targetBrightness = frame.Brightness;
            bool colorChanged = !effect.UsesUserColor && (!_hasWrittenFrame || frame.PaletteIndex != _lastPaletteIndex);
            if (colorChanged)
            {
                _lastPaletteIndex = frame.PaletteIndex;
                _lastLeft = frame.Left;
                _lastCenter = frame.Left;
                _lastRight = frame.Left;
                if (KeyboardBackLight.GetCachedSupportsRgb())
                {
                    KeyboardBackLight.SetColourRealtime(frame.Left.R, frame.Left.G, frame.Left.B);
                }
            }

            if (ShouldSendBrightnessWrite(_lastBrightness, targetBrightness) || (colorChanged && !_hasWrittenFrame))
            {
                _lastBrightness = targetBrightness;
                KeyboardBackLight.SetBrightnessRealtime(targetBrightness);
            }

            _hasWrittenFrame = true;
        }

        private static void WriteRgbFrame(in EffectFrameSample frame)
        {
            if (!KeyboardBackLight.GetCachedSupportsRgb())
            {
                return;
            }

            bool multiZone = frame.IsMultiZone && KeyboardBackLight.GetCachedMultiZone();
            bool anyColorWritten = multiZone
                ? WriteChangedZones(in frame)
                : WriteChangedUniformColor(frame.Left);

            if (anyColorWritten || _lastBrightness != frame.Brightness)
            {
                _lastBrightness = frame.Brightness;
                KeyboardBackLight.SetBrightnessRealtime(frame.Brightness);
            }

            _hasWrittenFrame = true;
        }

        private static bool WriteChangedUniformColor(ClevoRgbColor next)
        {
            if (!IsColorDeltaSignificant(_lastLeft, next, !_hasWrittenFrame))
            {
                return false;
            }

            _lastLeft = next;
            _lastCenter = next;
            _lastRight = next;
            KeyboardBackLight.SetColourRealtime(next.R, next.G, next.B);
            return true;
        }

        private static bool WriteChangedZones(in EffectFrameSample frame)
        {
            bool written = false;
            bool force = !_hasWrittenFrame;
            if (IsColorDeltaSignificant(_lastLeft, frame.Left, force))
            {
                _lastLeft = frame.Left;
                KeyboardBackLight.SetZoneColourRealtime(0, frame.Left.R, frame.Left.G, frame.Left.B);
                written = true;
            }

            if (IsColorDeltaSignificant(_lastCenter, frame.Center, force))
            {
                _lastCenter = frame.Center;
                KeyboardBackLight.SetZoneColourRealtime(1, frame.Center.R, frame.Center.G, frame.Center.B);
                written = true;
            }

            if (IsColorDeltaSignificant(_lastRight, frame.Right, force))
            {
                _lastRight = frame.Right;
                KeyboardBackLight.SetZoneColourRealtime(2, frame.Right.R, frame.Right.G, frame.Right.B);
                written = true;
            }

            return written;
        }

        private static bool ShouldSendBrightnessWrite(int prev, byte targetBrightness)
        {
            if (prev < 0) return true;
            if (targetBrightness == prev) return false;
            if (targetBrightness == 0 || prev == 0) return true;
            int minDelta = targetBrightness <= 24 ? 1 : 2;
            return Math.Abs(targetBrightness - prev) >= minDelta;
        }

        private static bool IsColorDeltaSignificant(ClevoRgbColor a, ClevoRgbColor b, bool force) =>
            force || ChannelChanged(a.R, b.R) || ChannelChanged(a.G, b.G) || ChannelChanged(a.B, b.B);

        private static bool ChannelChanged(byte prev, byte next) =>
            prev != next && (prev == 0 || prev == 255 || next == 0 || next == 255 || Math.Abs(prev - next) >= 2);
    }
}
