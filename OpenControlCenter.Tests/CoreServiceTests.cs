using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using OpenControlCenter.Controls;
using OpenControlCenter.Services;
using OpenControlCenter.Utility;
using Xunit;

namespace OpenControlCenter.Tests
{
    public sealed class CoreServiceTests
    {
        [Fact]
        public void Localization_AllSeventeenBuiltInPacksLoadCleanly()
        {
            LocalizationManager.Initialize();
            string previousLanguage = LocalizationManager.CurrentLanguage;
            var languages = LocalizationManager.SupportedLanguages;

            Assert.True(languages.Count >= 17, $"Expected >= 17 packs, found {languages.Count}");

            IReadOnlyDictionary<string, string>? latestSnapshot = null;
            void Handler(IReadOnlyDictionary<string, string> snap) => latestSnapshot = snap;
            LocalizationManager.StringsApplied += Handler;
            try
            {
                foreach (var lang in languages)
                {
                    LocalizationManager.SetLanguage(lang.Code, saveToRegistry: false);
                    Assert.Equal(lang.Code, LocalizationManager.CurrentLanguage);
                    Assert.NotNull(latestSnapshot);
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("AppTitle")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("FanAuto")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DashboardIntegratedGpu")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DashboardDedicatedGpu")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DashboardGpuMuxDisabled")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DashboardGpuPowerSaverDisabled")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("PerfPowerSaverConfirmTitle")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("PerfPowerSaverConfirmMessage")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DlgDriverSetupTitle")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DlgDriverSetupMsg")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DlgDriverInstalledTitle")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DlgDriverInstalledMsg")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DlgDriverErrorTitle")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DlgDriverErrorMsg")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DlgDriverReinstallConfirm")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DlgDriverInstallConfirm")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DlgDriverUninstallConfirm")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DlgDriverUninstallDone")));
                    Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.T("DlgDriverUninstallErr")));
                }

                // Path traversal / invalid code falls back safely to en-us
                LocalizationManager.SetLanguage(@"..\..\Windows\System32\drivers\etc\hosts", saveToRegistry: false);
                Assert.Equal("en-us", LocalizationManager.CurrentLanguage);
            }
            finally
            {
                LocalizationManager.StringsApplied -= Handler;
                LocalizationManager.SetLanguage(previousLanguage, saveToRegistry: false);
            }
        }

        [Fact]
        public void FanCurveMath_ClampCurve_EnforcesBoundsAndMonotonicity()
        {
            var clamped = FanCurveMath.ClampCurve(
                new[] { 10, 10, 5, 200 },
                new byte[] { 150, 40, 60, 50 });

            Assert.Equal(4, clamped.Temps.Length);
            Assert.True(clamped.Temps[0] >= FanCurveMath.MinTemp);
            Assert.True(clamped.Temps[0] < clamped.Temps[1]);
            Assert.True(clamped.Temps[1] < clamped.Temps[2]);
            Assert.True(clamped.Temps[2] < clamped.Temps[3]);
            Assert.True(clamped.Temps[3] <= FanCurveMath.MaxTemp);

            for (int i = 0; i < clamped.Duties.Length; i++)
            {
                Assert.InRange(clamped.Duties[i], 0, 100);
                if (i > 0) Assert.True(clamped.Duties[i] >= clamped.Duties[i - 1]);
            }
        }

        [Fact]
        public void FanCurveMath_EvaluateDuty_InterpolatesLinearly()
        {
            var curve = new FanCurveData(new[] { 40, 60, 80, 100 }, new byte[] { 20, 40, 80, 100 });

            Assert.Equal(20, FanCurveMath.EvaluateDuty(curve, 30));
            Assert.Equal(30, FanCurveMath.EvaluateDuty(curve, 50));
            Assert.Equal(60, FanCurveMath.EvaluateDuty(curve, 70));
            Assert.Equal(100, FanCurveMath.EvaluateDuty(curve, 100));
        }

        [Fact]
        public void AcpiDriverInstaller_VerifiesDefaultPackageAndRejectsTamperedCopy()
        {
            Assert.True(
                AcpiDriverInstaller.VerifyDriverPackage(out string reason),
                $"Default AcpiBridge package failed verification: {reason}");

            string baseDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AcpiBridge");
            string tamperDir = Path.Combine(Path.GetTempPath(), "ClevoTamperTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tamperDir);
            try
            {
                foreach (string file in Directory.GetFiles(baseDir))
                {
                    File.Copy(file, Path.Combine(tamperDir, Path.GetFileName(file)), overwrite: true);
                }

                // Non-default folder location must always be rejected
                Assert.False(AcpiDriverInstaller.VerifyDriverPackage(tamperDir, out _));
            }
            finally
            {
                if (Directory.Exists(tamperDir))
                {
                    Directory.Delete(tamperDir, recursive: true);
                }
            }
        }

        [Fact]
        public void SimulatedHardware_FanFiveModesAndDisabledStatesWorkCorrectly()
        {
            var sim = new SimulatedClevoHardwareService();
            FanSnapshot initial = sim.GetFanSnapshot();

            Assert.True(initial.SupportedModes.IsAutoSupported);
            Assert.True(initial.SupportedModes.IsMaxSupported);
            Assert.False(initial.SupportedModes.IsAntiDustSupported);
            Assert.False(initial.SupportedModes.IsMaxQSupported);
            Assert.True(initial.SupportedModes.IsCustomSupported);

            // Attempting to switch to unsupported MaxQ does not mutate state
            sim.SetFanMode(Fan.Mode.MaxQ);
            Assert.Equal(Fan.Mode.Auto, sim.GetFanSnapshot().Mode);

            // Enabling model capabilities allows MaxQ and AntiDust
            sim.ConfigureFanSupport(antiDustSupported: true, maxQSupported: true);
            FanSnapshot updated = sim.GetFanSnapshot();
            Assert.True(updated.SupportedModes.IsAntiDustSupported);
            Assert.True(updated.SupportedModes.IsMaxQSupported);

            sim.SetFanMode(Fan.Mode.MaxQ);
            Assert.Equal(Fan.Mode.MaxQ, sim.GetFanSnapshot().Mode);

            var customCurve = new FanCurveData(new[] { 42, 62, 78, 92 }, new byte[] { 30, 55, 85, 100 });
            sim.ApplyCustomFanCurves(customCurve, customCurve);
            Assert.Equal(Fan.Mode.Custom, sim.GetFanSnapshot().Mode);
            Assert.Equal(42, sim.GetFanSnapshot().CpuFan.T1);
        }

        [Fact]
        public void SimulatedHardware_LightingHardwareAndSoftwareModesRespectBatteryLock()
        {
            var sim = new SimulatedClevoHardwareService();
            KeyboardSnapshot acSnap = sim.GetKeyboardSnapshot();

            Assert.True(acSnap.SoftwareEffectsAllowed);
            Assert.False(acSnap.IsRunningOnBattery);
            Assert.Contains(acSnap.AvailableEffects, e => !e.IsSoftware);
            Assert.Contains(acSnap.AvailableEffects, e => e.IsSoftware);
            Assert.DoesNotContain(acSnap.AvailableEffects, e => e.Id == 0);
            Assert.Contains(acSnap.AvailableEffects, e => e.Id == KeyboardEffects.RandomColor.Id && e.HardwareCommandCode == 0x70000000u);
            Assert.Contains(acSnap.AvailableEffects, e => e.Id == KeyboardEffects.SoftwareHeartbeat.Id);
            Assert.Contains(acSnap.AvailableEffects, e => e.Id == KeyboardEffects.SoftwarePulsatingBlink.Id);
            Assert.Contains(acSnap.AvailableEffects, e => e.Id == KeyboardEffects.SoftwareColorWave.Id);
            Assert.Contains(acSnap.AvailableEffects, e => e.Id == KeyboardEffects.SoftwareColorShift.Id);

            sim.SelectEffect(KeyboardEffects.SoftwareCycle);
            Assert.Equal(KeyboardEffects.SoftwareCycle.Id, sim.GetKeyboardSnapshot().ActiveEffect?.Id);

            // Unplugging AC must disable software effects & strip them from active state
            sim.HandleSystemPowerBroadcast(isAcOnline: false);
            KeyboardSnapshot batSnap = sim.GetKeyboardSnapshot();
            Assert.True(batSnap.IsRunningOnBattery);
            Assert.False(batSnap.SoftwareEffectsAllowed);
            Assert.DoesNotContain(batSnap.AvailableEffects, e => e.IsSoftware);

            // Re-plugging AC restores software effect availability
            sim.HandleSystemPowerBroadcast(isAcOnline: true);
            KeyboardSnapshot acRestored = sim.GetKeyboardSnapshot();
            Assert.False(acRestored.IsRunningOnBattery);
            Assert.True(acRestored.SoftwareEffectsAllowed);
            Assert.Contains(acRestored.AvailableEffects, e => e.IsSoftware);
        }

        [Fact]
        public void SimulatedHardware_BatteryFlexiChargerValidatesThresholds()
        {
            var sim = new SimulatedClevoHardwareService();
            Assert.False(sim.SetBatteryChargeMode(BatteryChargeMode.Custom, 85, 80));
            Assert.True(sim.SetBatteryChargeMode(BatteryChargeMode.Custom, 60, 80));

            var snap = sim.GetSystemControlSnapshot();
            Assert.Equal(BatteryChargeMode.Custom, snap.BatteryCharge.Mode);
            Assert.Equal(60, snap.BatteryCharge.StartThreshold);
            Assert.Equal(80, snap.BatteryCharge.StopThreshold);
        }

        [Fact]
        public void WindowScalingMath_HighDpiRemainsBoundedToWorkArea()
        {
            // 1920x1080 work area at 125% (120 DPI), 150% (144 DPI), 175% (168 DPI)
            foreach (uint dpi in new uint[] { 96, 120, 144, 168 })
            {
                ScaledWindowBounds b = WindowScalingMath.ComputeInitialBounds(1920, 1032, dpi);
                Assert.True(b.Width <= (int)(1920 * 0.86), $"DPI {dpi} width {b.Width} too large");
                Assert.True(b.Height <= (int)(1032 * 0.86), $"DPI {dpi} height {b.Height} too large");
                Assert.True(b.MinWidth < b.Width);
                Assert.True(b.MinHeight < b.Height);
            }

            ScaledWindowBounds at125 = WindowScalingMath.ComputeInitialBounds(1920, 1032, 120);
            Assert.True(at125.Width < 1400 && at125.Height < 900);
        }

        [Fact]
        public void KeyboardEffects_CycleAndColorfulBreathMatchRainbowPalette()
        {
            int dur = 1000;
            Assert.True(KeyboardEffectPreviewSampler.TryComputeEffectColor(new EffectSampleRequest(KeyboardEffects.SoftwareCycle.Id, dur, 0, new ClevoRgbColor(0, 0, 0), 255), out EffectSampleResult s0));
            Assert.Equal((255, 0, 0), (s0.Color.R, s0.Color.G, s0.Color.B));

            Assert.True(KeyboardEffectPreviewSampler.TryComputeEffectColor(new EffectSampleRequest(KeyboardEffects.SoftwareCycle.Id, dur, 1000, new ClevoRgbColor(0, 0, 0), 255), out EffectSampleResult s1));
            Assert.Equal((255, 255, 0), (s1.Color.R, s1.Color.G, s1.Color.B));

            Assert.True(KeyboardEffectPreviewSampler.TryComputeEffectColor(new EffectSampleRequest(KeyboardEffects.SoftwareCycle.Id, dur, 3000, new ClevoRgbColor(0, 0, 0), 255), out EffectSampleResult s3));
            Assert.Equal((0, 255, 255), (s3.Color.R, s3.Color.G, s3.Color.B));

            // Colorful Breath reaches 0% dark at cycle boundaries (0ms, 2000ms) and switches color cleanly while dark.
            Assert.True(KeyboardEffectPreviewSampler.TryComputeEffectColor(new EffectSampleRequest(KeyboardEffects.SoftwareBreathColor.Id, dur, 0, new ClevoRgbColor(0, 0, 0), 255), out EffectSampleResult t0));
            Assert.Equal((255, 0, 0), (t0.Color.R, t0.Color.G, t0.Color.B));
            Assert.Equal((byte)0, t0.Brightness);

            Assert.True(KeyboardEffectPreviewSampler.TryComputeEffectColor(new EffectSampleRequest(KeyboardEffects.SoftwareBreathColor.Id, dur, 900, new ClevoRgbColor(0, 0, 0), 255), out EffectSampleResult br0));
            Assert.Equal((255, 0, 0), (br0.Color.R, br0.Color.G, br0.Color.B));
            Assert.True(br0.Brightness > 200);

            Assert.True(KeyboardEffectPreviewSampler.TryComputeEffectColor(new EffectSampleRequest(KeyboardEffects.SoftwareBreathColor.Id, dur, 1000, new ClevoRgbColor(0, 0, 0), 255), out EffectSampleResult peak));
            Assert.Equal((byte)255, peak.Brightness);

            Assert.True(KeyboardEffectPreviewSampler.TryComputeEffectColor(new EffectSampleRequest(KeyboardEffects.SoftwareBreathColor.Id, dur, 2000, new ClevoRgbColor(0, 0, 0), 255), out EffectSampleResult t1));
            Assert.Equal((255, 255, 0), (t1.Color.R, t1.Color.G, t1.Color.B));
            Assert.Equal((byte)0, t1.Brightness);

            Assert.True(KeyboardEffectPreviewSampler.TryComputeEffectColor(new EffectSampleRequest(KeyboardEffects.SoftwareBreathColor.Id, dur, 2900, new ClevoRgbColor(0, 0, 0), 255), out EffectSampleResult br1));
            Assert.Equal((255, 255, 0), (br1.Color.R, br1.Color.G, br1.Color.B));

            // Single-color Breath also reaches 0% at trough and 100% at peak without a bright floor.
            Assert.True(KeyboardEffectPreviewSampler.TryComputeEffectColor(new EffectSampleRequest(KeyboardEffects.SoftwareBreath.Id, dur, 0, new ClevoRgbColor(10, 20, 30), 255), out EffectSampleResult sbMin));
            Assert.Equal((byte)0, sbMin.Brightness);
            Assert.True(KeyboardEffectPreviewSampler.TryComputeEffectColor(new EffectSampleRequest(KeyboardEffects.SoftwareBreath.Id, dur, 1000, new ClevoRgbColor(10, 20, 30), 255), out EffectSampleResult sbMax));
            Assert.Equal((byte)255, sbMax.Brightness);

            var sim = new SimulatedClevoHardwareService();
            sim.SelectEffect(KeyboardEffects.SoftwareCycle);
            Assert.NotNull(sim.GetKeyboardSnapshot().LiveEffectColor);
        }

        [Fact]
        public void KeyboardEffects_HardwareCommandCodesMatchOemSpec()
        {
            Assert.Equal(0x1002A000u, KeyboardEffects.Breath.HardwareCommandCode);
            Assert.Equal(new byte[] { 0x00, 0xA0, 0x02, 0x10 }, BitConverter.GetBytes(KeyboardEffects.Breath.HardwareCommandCode));
            Assert.Equal(0x33010000u, KeyboardEffects.Cycle.HardwareCommandCode);
            Assert.Equal(new byte[] { 0x00, 0x00, 0x01, 0x33 }, BitConverter.GetBytes(KeyboardEffects.Cycle.HardwareCommandCode));
            Assert.Equal(0xB0000000u, KeyboardEffects.Wave.HardwareCommandCode);
            Assert.Equal(0x80000000u, KeyboardEffects.Dance.HardwareCommandCode);
            Assert.Equal(0x90000000u, KeyboardEffects.Tempo.HardwareCommandCode);
            Assert.Equal(0xA0000000u, KeyboardEffects.Flash.HardwareCommandCode);
            Assert.Equal(0x70000000u, KeyboardEffects.RandomColor.HardwareCommandCode);

            KeyboardEffect[] iteOnly =
            {
                KeyboardEffects.Reactive, KeyboardEffects.Ripple, KeyboardEffects.Rainbow,
                KeyboardEffects.Marquee, KeyboardEffects.Raindrop, KeyboardEffects.Aurora, KeyboardEffects.Spark
            };
            foreach (KeyboardEffect eff in iteOnly)
            {
                Assert.Equal(0u, eff.HardwareCommandCode);
                Assert.Equal((byte)0, eff.UniqId);
                Assert.True(eff.IsIteHardwareEffect);
            }
        }

        [Fact]
        public void KeyboardEffects_CapabilityMatrixFiltersAppropriately()
        {
            var monoCaps = new KeyboardHardwareCapabilities
            {
                SupportsBacklight = true,
                SupportsRgb = false,
                SupportsHardwareEffects = false,
                SupportsMultiZone = false
            };
            KeyboardEffect[] mono = KeyboardEffects.GetAvailableEffects(monoCaps, allowSoftwareEffects: true);
            Assert.Equal(new[] { KeyboardEffects.SoftwareBreath.Id, KeyboardEffects.SoftwareHeartbeat.Id }, mono.Select(e => e.Id));

            var singleRgbCaps = new KeyboardHardwareCapabilities
            {
                SupportsBacklight = true,
                SupportsRgb = true,
                SupportsHardwareEffects = false,
                SupportsMultiZone = false
            };
            KeyboardEffect[] singleRgb = KeyboardEffects.GetAvailableEffects(singleRgbCaps, allowSoftwareEffects: true);
            Assert.Contains(singleRgb, e => e.Id == KeyboardEffects.SoftwareBreath.Id);
            Assert.Contains(singleRgb, e => e.Id == KeyboardEffects.SoftwareHeartbeat.Id);
            Assert.Contains(singleRgb, e => e.Id == KeyboardEffects.SoftwareCycle.Id);
            Assert.Contains(singleRgb, e => e.Id == KeyboardEffects.SoftwareBreathColor.Id);
            Assert.Contains(singleRgb, e => e.Id == KeyboardEffects.SoftwarePulsatingBlink.Id);
            Assert.DoesNotContain(singleRgb, e => e.Id == KeyboardEffects.SoftwareColorWave.Id || e.Id == KeyboardEffects.SoftwareColorShift.Id);

            var threeZoneNonIte = new KeyboardHardwareCapabilities
            {
                SupportsBacklight = true,
                SupportsRgb = true,
                SupportsHardwareEffects = true,
                SupportsMultiZone = true,
                SupportsIteDirectHid = false
            };
            KeyboardEffect[] threeZoneSw = KeyboardEffects.GetAvailableEffects(threeZoneNonIte, allowSoftwareEffects: true);
            Assert.Contains(threeZoneSw, e => e.Id == KeyboardEffects.Wave.Id);
            Assert.DoesNotContain(threeZoneSw, e => e.Id == KeyboardEffects.WaveRightLeft.Id || e.Id == KeyboardEffects.WaveBottomTop.Id || e.Id == KeyboardEffects.WaveTopBottom.Id);
            Assert.Contains(threeZoneSw, e => e.Id == KeyboardEffects.RandomColor.Id);
            Assert.Contains(threeZoneSw, e => e.Id == KeyboardEffects.SoftwareHeartbeat.Id);
            Assert.Contains(threeZoneSw, e => e.Id == KeyboardEffects.SoftwareBreathColor.Id);
            Assert.Contains(threeZoneSw, e => e.Id == KeyboardEffects.SoftwarePulsatingBlink.Id);
            Assert.Contains(threeZoneSw, e => e.Id == KeyboardEffects.SoftwareColorWave.Id);
            Assert.Contains(threeZoneSw, e => e.Id == KeyboardEffects.SoftwareColorShift.Id);

            var iteCaps = new KeyboardHardwareCapabilities
            {
                SupportsBacklight = true,
                SupportsRgb = true,
                SupportsHardwareEffects = true,
                SupportsMultiZone = true,
                SupportsIteDirectHid = true
            };
            KeyboardEffect[] ite = KeyboardEffects.GetAvailableEffects(iteCaps, allowSoftwareEffects: false);
            Assert.Contains(ite, e => e.Id == KeyboardEffects.WaveLeftRight.Id);
            Assert.Contains(ite, e => e.Id == KeyboardEffects.WaveRightLeft.Id);
            Assert.Contains(ite, e => e.Id == KeyboardEffects.WaveBottomTop.Id);
            Assert.Contains(ite, e => e.Id == KeyboardEffects.WaveTopBottom.Id);
            Assert.Contains(ite, e => e.Id == KeyboardEffects.Reactive.Id);
            Assert.Contains(ite, e => e.Id == KeyboardEffects.Ripple.Id);
            Assert.Contains(ite, e => e.Id == KeyboardEffects.Rainbow.Id);
            Assert.Contains(ite, e => e.Id == KeyboardEffects.Marquee.Id);
            Assert.Contains(ite, e => e.Id == KeyboardEffects.Raindrop.Id);
            Assert.Contains(ite, e => e.Id == KeyboardEffects.Aurora.Id);
            Assert.Contains(ite, e => e.Id == KeyboardEffects.Spark.Id);
        }

        [Fact]
        public void KeyboardEffectPatterns_HeartbeatBlinkAndMultiZoneEvaluateAccurately()
        {
            const int dur = 1000;
            var userColor = new ClevoRgbColor(12, 34, 56);

            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.SoftwareHeartbeat.Id, dur, 77, userColor, 255), out EffectFrameSample hbFirst));
            Assert.Equal(userColor, hbFirst.Left);
            Assert.InRange(hbFirst.Brightness, 30, 120);

            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.SoftwareHeartbeat.Id, dur, 198, userColor, 255), out EffectFrameSample hbGap));
            Assert.Equal((byte)0, hbGap.Brightness);

            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.SoftwareHeartbeat.Id, dur, 352, userColor, 255), out EffectFrameSample hbSecond));
            Assert.Equal((byte)255, hbSecond.Brightness);

            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.SoftwareHeartbeat.Id, dur, 770, userColor, 255), out EffectFrameSample hbRest));
            Assert.Equal((byte)0, hbRest.Brightness);

            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.SoftwarePulsatingBlink.Id, dur, 187.5, userColor, 255), out EffectFrameSample pbOn0));
            Assert.Equal((byte)255, pbOn0.Brightness);
            Assert.Equal(new ClevoRgbColor(255, 0, 0), pbOn0.Left);

            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.SoftwarePulsatingBlink.Id, dur, 562.5, userColor, 255), out EffectFrameSample pbOff0));
            Assert.Equal((byte)0, pbOff0.Brightness);

            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.SoftwarePulsatingBlink.Id, dur, 937.5, userColor, 255), out EffectFrameSample pbOn1));
            Assert.Equal((byte)255, pbOn1.Brightness);
            Assert.Equal(new ClevoRgbColor(255, 255, 0), pbOn1.Left);

            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.SoftwareColorWave.Id, dur, 0, userColor, 255), out EffectFrameSample cw0));
            Assert.True(cw0.IsMultiZone);
            Assert.Equal((byte)255, cw0.Brightness);
            Assert.Equal(new ClevoRgbColor(255, 0, 0), cw0.Left);
            Assert.Equal(new ClevoRgbColor(0, 0, 255), cw0.Center);
            Assert.Equal(new ClevoRgbColor(0, 255, 0), cw0.Right);

            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.SoftwareColorShift.Id, dur, 0, userColor, 255), out EffectFrameSample cs0));
            Assert.True(cs0.IsMultiZone);
            Assert.Equal(new ClevoRgbColor(255, 0, 0), cs0.Left);
            Assert.Equal(new ClevoRgbColor(0, 255, 0), cs0.Center);
            Assert.Equal(new ClevoRgbColor(0, 0, 255), cs0.Right);

            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.SoftwareColorShift.Id, dur, 1200, userColor, 255), out EffectFrameSample cs1));
            Assert.Equal(new ClevoRgbColor(0, 0, 255), cs1.Left);
            Assert.Equal(new ClevoRgbColor(255, 0, 0), cs1.Center);
            Assert.Equal(new ClevoRgbColor(0, 255, 0), cs1.Right);

            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.Flash.Id, dur, 50, userColor, 255), out EffectFrameSample flashOn));
            Assert.Equal((byte)255, flashOn.Brightness);
            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.Flash.Id, dur, 300, userColor, 255), out EffectFrameSample flashOff));
            Assert.Equal((byte)0, flashOff.Brightness);

            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.Dance.Id, dur, 100, userColor, 255), out EffectFrameSample dance));
            Assert.True(dance.IsMultiZone);
            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.Tempo.Id, dur, 100, userColor, 255), out EffectFrameSample tempo));
            Assert.True(tempo.IsMultiZone);
            Assert.True(KeyboardEffectPreviewSampler.TrySampleFrame(new EffectSampleRequest(KeyboardEffects.RandomColor.Id, dur, 100, userColor, 255), out EffectFrameSample rand));
            Assert.True(rand.IsMultiZone);
        }

        [Fact]
        public void SimulatedHardware_SwitchTogglesPersistAndRaiseHardwareEvent()
        {
            var sim = new SimulatedClevoHardwareService();
            int events = 0;
            sim.HardwareStateChanged += () => events++;

            sim.SetTouchpadEnabled(false);
            sim.SetCameraEnabled(false);
            sim.SetMicrophoneEnabled(false);
            sim.SetAirplaneMode(true);
            sim.SetWinKeyLock(true);
            sim.SetFnLock(false);

            SystemControlSnapshot snap = sim.GetSystemControlSnapshot();
            Assert.False(snap.TouchpadEnabled);
            Assert.False(snap.CameraEnabled);
            Assert.False(snap.MicrophoneEnabled);
            Assert.True(snap.AirplaneModeEnabled);
            Assert.True(snap.WinKeyLocked);
            Assert.False(snap.FnLocked);
            Assert.True(events >= 6);
        }

        [Fact]
        public void Localization_AllPacksContainEnglishParityAndTrayKeys()
        {
            LocalizationManager.Initialize();
            string previousLanguage = LocalizationManager.CurrentLanguage;
            string locDir = LocalizationManager.LocalizationFolder;
            string[] trayKeys =
            {
                "TrayOpen", "TrayFanProfile", "TrayPerfProfile", "TrayExit", "TraySimMode",
                "FanAuto", "FanMax", "FanAntiDust", "FanMaxQ", "FanCustom",
                "PerfQuiet", "PerfPowerSaver", "PerfPerformance", "PerfEntertainment",
                "KbBacklightHeader"
            };

            static Dictionary<string, string> ReadRawIni(string path)
            {
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string rawLine in File.ReadLines(path))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line[..eq].Trim();
                    if (key == "_Name") continue;
                    map[key] = line[(eq + 1)..];
                }
                return map;
            }

            Dictionary<string, string> enRaw = ReadRawIni(Path.Combine(locDir, "en-us.ini"));
            foreach (string trayKey in trayKeys)
            {
                Assert.True(enRaw.ContainsKey(trayKey), $"Missing tray key '{trayKey}' in en-us.ini");
            }

            try
            {
                foreach (LanguageOption lang in LocalizationManager.SupportedLanguages)
                {
                    string iniPath = Path.Combine(locDir, $"{lang.Code}.ini");
                    Assert.True(File.Exists(iniPath), $"Missing localization file: {iniPath}");
                    Dictionary<string, string> raw = ReadRawIni(iniPath);

                    List<string> missing = enRaw.Keys
                        .Where(k => !raw.TryGetValue(k, out string? v) || string.IsNullOrWhiteSpace(v))
                        .ToList();
                    Assert.True(missing.Count == 0, $"{lang.Code}.ini missing {missing.Count} keys: {string.Join(", ", missing.Take(5))}");

                    LocalizationManager.SetLanguage(lang.Code, saveToRegistry: false);
                    foreach (string trayKey in trayKeys)
                    {
                        string val = LocalizationManager.T(trayKey);
                        Assert.False(string.IsNullOrWhiteSpace(val), $"{lang.Code}: empty value for '{trayKey}'");
                        Assert.NotEqual(trayKey, val);
                    }
                }
            }
            finally
            {
                LocalizationManager.SetLanguage(previousLanguage, saveToRegistry: false);
            }
        }

        [Fact]
        public void KeyboardLayoutCatalog_ResolvesClevoAndOdmModelsAccurately()
        {
            Assert.Equal(KeyboardLayoutId.CompactNumpad15,
                KeyboardLayoutCatalog.ResolveAutoLayout("Aspire A715-59G", "Kelilu_RTH"));
            Assert.Equal(KeyboardLayoutId.CompactNumpad15,
                KeyboardLayoutCatalog.ResolveAutoLayout("NH5x_NPx0", "NH50"));
            Assert.Equal(KeyboardLayoutId.SlimNumpad15,
                KeyboardLayoutCatalog.ResolveAutoLayout("NL50CU", "NL5x"));
            Assert.Equal(KeyboardLayoutId.CompactTkl14,
                KeyboardLayoutCatalog.ResolveAutoLayout("NV41MZ", "NV40MB"));
            Assert.Equal(KeyboardLayoutId.CompactTkl14,
                KeyboardLayoutCatalog.ResolveAutoLayout("L140CU", "L14x"));

            Assert.Equal("clevo_15_nh", KeyboardLayoutCatalog.GetAssetKey(KeyboardLayoutId.CompactNumpad15));
            Assert.Equal("clevo_15_nl", KeyboardLayoutCatalog.GetAssetKey(KeyboardLayoutId.SlimNumpad15));
            Assert.Equal("clevo_14_tkl", KeyboardLayoutCatalog.GetAssetKey(KeyboardLayoutId.CompactTkl14));
        }

        [Fact]
        public void BatteryControl_ResolveBatteryIconGlyphTracksPercentAndCharging()
        {
            Assert.Equal("\uEBA0", BatteryControl.ResolveBatteryIconGlyph(0, isCharging: false));
            Assert.Equal("\uEBA5", BatteryControl.ResolveBatteryIconGlyph(50, isCharging: false));
            Assert.Equal("\uEBA8", BatteryControl.ResolveBatteryIconGlyph(78, isCharging: false));
            Assert.Equal("\uEBAA", BatteryControl.ResolveBatteryIconGlyph(100, isCharging: false));

            Assert.Equal("\uEBAB", BatteryControl.ResolveBatteryIconGlyph(0, isCharging: true));
            Assert.Equal("\uEBB3", BatteryControl.ResolveBatteryIconGlyph(78, isCharging: true));
            Assert.Equal("\uEBB5", BatteryControl.ResolveBatteryIconGlyph(100, isCharging: true));

            Assert.Equal("\uEBB6", BatteryControl.ResolveBatteryIconGlyph(0, isCharging: false, smartCharge: true));
            Assert.Equal("\uEBBE", BatteryControl.ResolveBatteryIconGlyph(78, isCharging: false, smartCharge: true));
            Assert.Equal("\uEBC0", BatteryControl.ResolveBatteryIconGlyph(100, isCharging: false, smartCharge: true));
        }

        [Fact]
        public void GpuUsageMonitor_AggregatesPdhInstancesByLuidAndMaxEngine()
        {
            var samples = new[]
            {
                ("pid_100_luid_0x00000000_0x0001205B_phys_0_eng_0_engtype_3D", 12.5),
                ("pid_200_luid_0x00000000_0x0001205B_phys_0_eng_0_engtype_3D", 7.5),
                ("pid_200_luid_0x00000000_0x0001205B_phys_0_eng_1_engtype_Copy", 4.0),
                ("pid_300_luid_0x00000000_0x0B47F665_phys_0_eng_0_engtype_3D", 64.0),
                ("pid_400_luid_0x00000000_0x0B47F665_phys_0_eng_2_engtype_VideoDecode", 48.0),
            };

            var totals = GpuUsageMonitor.AggregatePdhEngineInstances(samples);

            Assert.Equal(20.0, totals[0x0001205BUL], precision: 2);
            Assert.Equal(64.0, totals[0x0B47F665UL], precision: 2);
        }

        [Fact]
        public void GpuUsageMonitor_ResolvesOptimusAndMuxDisabledStates()
        {
            var igpu = new GpuAdapterInfo("Intel(R) UHD Graphics", 0x8086, 128UL * 1024 * 1024, 0x1205BUL);
            var dgpu = new GpuAdapterInfo("NVIDIA GeForce RTX 3050 6GB Laptop GPU", 0x10DE, 6002UL * 1024 * 1024, 0xB47F665UL);
            var usage = new Dictionary<ulong, double>
            {
                [0x1205BUL] = 18.0,
                [0xB47F665UL] = 72.0,
            };

            // Dual GPU hybrid mode: both active
            var hybrid = GpuUsageMonitor.ResolveGpuStatus(
                new[] { igpu, dgpu }, usage,
                gpuMuxSupported: true, gpuMuxDiscreteOnly: false,
                nvidiaPresentHint: true, gpuModelHint: dgpu.Description);
            Assert.True(hybrid.HasIntegratedGpu);
            Assert.False(hybrid.IsIntegratedDisabled);
            Assert.Equal(18.0, hybrid.IntegratedUsagePercent);
            Assert.True(hybrid.HasDedicatedGpu);
            Assert.Equal(72.0, hybrid.DedicatedUsagePercent);

            // MUX discrete-only with iGPU still listed: iGPU visibly disabled & forced to 0%
            var muxBothVisible = GpuUsageMonitor.ResolveGpuStatus(
                new[] { igpu, dgpu }, usage,
                gpuMuxSupported: true, gpuMuxDiscreteOnly: true,
                nvidiaPresentHint: true, gpuModelHint: dgpu.Description);
            Assert.True(muxBothVisible.HasIntegratedGpu);
            Assert.True(muxBothVisible.IsIntegratedDisabled);
            Assert.Equal(0.0, muxBothVisible.IntegratedUsagePercent);
            Assert.Equal(72.0, muxBothVisible.DedicatedUsagePercent);

            // MUX discrete-only when firmware detached iGPU from DXGI: iGPU tile stays visible in disabled state
            var muxDgpuOnly = GpuUsageMonitor.ResolveGpuStatus(
                new[] { dgpu }, usage,
                gpuMuxSupported: true, gpuMuxDiscreteOnly: true,
                nvidiaPresentHint: true, gpuModelHint: dgpu.Description);
            Assert.True(muxDgpuOnly.HasIntegratedGpu);
            Assert.True(muxDgpuOnly.IsIntegratedDisabled);
            Assert.Equal(0.0, muxDgpuOnly.IntegratedUsagePercent);
            Assert.True(muxDgpuOnly.HasDedicatedGpu);
            Assert.Equal(72.0, muxDgpuOnly.DedicatedUsagePercent);

            // Integrated-only laptop
            var igpuOnly = GpuUsageMonitor.ResolveGpuStatus(
                new[] { igpu }, usage,
                gpuMuxSupported: false, gpuMuxDiscreteOnly: false,
                nvidiaPresentHint: false, gpuModelHint: string.Empty);
            Assert.True(igpuOnly.HasIntegratedGpu);
            Assert.False(igpuOnly.IsIntegratedDisabled);
            Assert.False(igpuOnly.HasDedicatedGpu);
            Assert.False(igpuOnly.IsDedicatedDisabled);
        }

        [Fact]
        public void GpuUsageMonitor_PowerSaverDisablesDedicatedAndKeepsIntegratedEnabled()
        {
            var igpu = new GpuAdapterInfo("Intel(R) UHD Graphics", 0x8086, 128UL * 1024 * 1024, 0x1205BUL);
            var dgpu = new GpuAdapterInfo("NVIDIA GeForce RTX 3050 6GB Laptop GPU", 0x10DE, 6002UL * 1024 * 1024, 0xB47F665UL);
            var usage = new Dictionary<ulong, double>
            {
                [0x1205BUL] = 24.0,
                [0xB47F665UL] = 45.0,
            };

            // Dual GPU listed + Power Saver active -> dGPU disabled at 0%, iGPU enabled with live %
            var dgpuPresent = GpuUsageMonitor.ResolveGpuStatus(
                new[] { igpu, dgpu }, usage,
                gpuMuxSupported: false, gpuMuxDiscreteOnly: false,
                nvidiaPresentHint: true, gpuModelHint: dgpu.Description,
                powerSaverActive: true);
            Assert.True(dgpuPresent.HasIntegratedGpu);
            Assert.False(dgpuPresent.IsIntegratedDisabled);
            Assert.Equal(24.0, dgpuPresent.IntegratedUsagePercent);
            Assert.True(dgpuPresent.HasDedicatedGpu);
            Assert.True(dgpuPresent.IsDedicatedDisabled);
            Assert.Equal(0.0, dgpuPresent.DedicatedUsagePercent);

            // Power Saver detached dGPU from DXGI -> card remains visible in disabled state via cached hint
            var dgpuDetached = GpuUsageMonitor.ResolveGpuStatus(
                new[] { igpu }, usage,
                gpuMuxSupported: false, gpuMuxDiscreteOnly: false,
                nvidiaPresentHint: true, gpuModelHint: dgpu.Description,
                powerSaverActive: true);
            Assert.True(dgpuDetached.HasIntegratedGpu);
            Assert.False(dgpuDetached.IsIntegratedDisabled);
            Assert.Equal(24.0, dgpuDetached.IntegratedUsagePercent);
            Assert.True(dgpuDetached.HasDedicatedGpu);
            Assert.True(dgpuDetached.IsDedicatedDisabled);
            Assert.Equal(0.0, dgpuDetached.DedicatedUsagePercent);
        }

        [Fact]
        public void WindowScalingMath_ComputesBoundedLayoutAcrossDpiAndResolutions()
        {
            ScaledWindowBounds standard = WindowScalingMath.ComputeInitialBounds(1920, 1040, 96);
            Assert.Equal(1060, standard.Width);
            Assert.Equal(700, standard.Height);
            Assert.True(standard.MinWidth <= standard.Width);
            Assert.True(standard.MinHeight <= standard.Height);

            ScaledWindowBounds highDpi = WindowScalingMath.ComputeInitialBounds(2560, 1440, 144);
            Assert.Equal(1325, highDpi.Width);
            Assert.Equal(875, highDpi.Height);

            ScaledWindowBounds compact = WindowScalingMath.ComputeInitialBounds(1280, 720, 192);
            Assert.True(compact.Width <= (int)Math.Floor(1280 * 0.86));
            Assert.True(compact.Height <= (int)Math.Floor(720 * 0.86));
        }

        [Fact]
        public void FanCurveMath_ClampsNonMonotonicAndEvaluatesInterpolation()
        {
            FanCurveData clamped = FanCurveMath.ClampCurve([10, 10, 99, 120], [110, 20, 80, 120]);
            Assert.Equal(FanCurveMath.MinTemp, clamped.Temps[0]);
            Assert.True(clamped.Temps[0] < clamped.Temps[1]);
            Assert.True(clamped.Temps[1] < clamped.Temps[2]);
            Assert.True(clamped.Temps[2] < clamped.Temps[3]);
            Assert.Equal(FanCurveMath.MaxTemp, clamped.Temps[3]);
            Assert.Equal((byte)100, clamped.Duties[0]);
            Assert.Equal((byte)100, clamped.Duties[3]);

            var linear = new FanCurveData([40, 60, 80, 100], [20, 40, 80, 100]);
            Assert.Equal(20, FanCurveMath.EvaluateDuty(linear, 35));
            Assert.Equal(30, FanCurveMath.EvaluateDuty(linear, 50));
            Assert.Equal(60, FanCurveMath.EvaluateDuty(linear, 70));
            Assert.Equal(100, FanCurveMath.EvaluateDuty(linear, 105));
        }

        [Fact]
        public void SimulatedClevoHardwareService_UpdatesModesAndTogglesSafely()
        {
            var sim = new SimulatedClevoHardwareService();
            bool initialTouchpad = sim.GetSystemControlSnapshot().TouchpadEnabled;
            bool nextTouchpad = sim.ToggleTouchpad();
            Assert.Equal(!initialTouchpad, nextTouchpad);

            sim.SetBatteryChargeMode(BatteryChargeMode.Custom, 65, 85);
            SystemControlSnapshot sys = sim.GetSystemControlSnapshot();
            Assert.Equal(BatteryChargeMode.Custom, sys.BatteryCharge.Mode);
            Assert.Equal(65, sys.BatteryCharge.StartThreshold);
            Assert.Equal(85, sys.BatteryCharge.StopThreshold);

            var customCpu = new FanCurveData([42, 62, 78, 92], [30, 55, 80, 100]);
            var customGpu = new FanCurveData([45, 65, 80, 95], [25, 50, 75, 100]);
            sim.ApplyCustomFanCurves(customCpu, customGpu);
            FanSnapshot fan = sim.GetFanSnapshot();
            Assert.Equal(Fan.Mode.Custom, fan.Mode);
            Assert.Equal((byte)42, fan.CpuFan.T1);
            Assert.Equal((byte)75, fan.Gpu1Fan.D3);
        }

        [Fact]
        public void KeyboardBackLight_SleepTimerCommandNeverOverflowsSubcommandByte()
        {
            uint cmdNegative = KeyboardBackLight.BuildSleepTimerCommand(-50);
            Assert.Equal(0x18u, cmdNegative >> 24);
            Assert.Equal(0xFFu, cmdNegative & 0xFFu);
            Assert.Equal(0u, (cmdNegative >> 8) & 0xFFFFu);

            uint cmdOverflow = KeyboardBackLight.BuildSleepTimerCommand(215999);
            Assert.Equal(0x18u, cmdOverflow >> 24);
            Assert.Equal(65535u, (cmdOverflow >> 8) & 0xFFFFu);
        }

        [Fact]
        public void InsydeDriver_RejectsOutOfBoundsLengthsBeforeNativeCall()
        {
            byte[] shortBuf = new byte[4];
            byte dummy = 0;

            Assert.Throws<ArgumentNullException>(() => InsydeDriver.SetDCHU_Data(121, null!, 4));
            Assert.Throws<ArgumentOutOfRangeException>(() => InsydeDriver.SetDCHU_Data(121, shortBuf, 256));
            Assert.Throws<ArgumentOutOfRangeException>(() => InsydeDriver.SetDCHU_Data(121, shortBuf, -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => InsydeDriver.SetDCHU_DataEx(121, shortBuf, 8, ref dummy));
            Assert.Throws<ArgumentOutOfRangeException>(() => InsydeDriver.ReadAppSettings(0, 0, 0, ref dummy));
            Assert.Throws<ArgumentOutOfRangeException>(() => InsydeDriver.WriteAppSettings(-1, 0, 1, ref dummy));
        }

        [Fact]
        public void Fan_ComputeSlopeClampsNegativeAndOverflowValues()
        {
            Assert.Equal(0, Fan.ComputeSlope(90, 20, 40, 80));
            Assert.Equal(4080, Fan.ComputeSlope(0, 100, 50, 50));
            Assert.InRange(Fan.ComputeSlope(10, 200, 40, 41), 0, 65535);
        }

        [Fact]
        public void ProcessRunner_ResolveSystemToolFailsClosedForUnknownBinaries()
        {
            Assert.Null(ProcessRunner.ResolveSystemTool("untrusted_cwd_tool.exe"));
            Assert.Null(ProcessRunner.ResolveSystemTool(""));

            string resolved = ProcessRunner.ResolveSystemTool("pnputil.exe");
            Assert.NotNull(resolved);
            Assert.StartsWith(Environment.SystemDirectory, resolved, StringComparison.OrdinalIgnoreCase);

            int code = ProcessRunner.Run("nonexistent_binary_poc.exe", "--test", 1000, out string output);
            Assert.Equal(-1, code);
            Assert.Equal(string.Empty, output);
        }

        private static bool CircleIntersectsRect(CurveObstacle obstacle, CurveLabelRect rect)
        {
            float nx = Math.Clamp(obstacle.X, rect.Left, rect.Right);
            float ny = Math.Clamp(obstacle.Y, rect.Top, rect.Bottom);
            float dx = obstacle.X - nx;
            float dy = obstacle.Y - ny;
            return dx * dx + dy * dy < (obstacle.Radius - 0.01f) * (obstacle.Radius - 0.01f);
        }

        private static void AssertInsidePlotAndClear(
            CurveLabelRect rect,
            float plotLeft,
            float plotTop,
            float plotWidth,
            float plotHeight,
            ReadOnlySpan<CurveObstacle> obstacles)
        {
            Assert.True(rect.Width > 0f && rect.Height > 0f);
            Assert.True(rect.Left >= plotLeft - 0.01f, $"Left {rect.Left} < {plotLeft}");
            Assert.True(rect.Right <= plotLeft + plotWidth + 0.01f, $"Right {rect.Right} > {plotLeft + plotWidth}");
            Assert.True(rect.Top >= plotTop - 10f - 0.01f, $"Top {rect.Top} < {plotTop - 10f}");
            Assert.True(rect.Bottom <= plotTop + plotHeight + 0.01f, $"Bottom {rect.Bottom} > {plotTop + plotHeight}");

            for (int i = 0; i < obstacles.Length; i++)
            {
                Assert.False(
                    CircleIntersectsRect(obstacles[i], rect),
                    $"Label {rect} intersects obstacle[{i}] ({obstacles[i]})");
            }
        }

        private static float PlotX(float plotLeft, float plotWidth, double celsius) =>
            plotLeft + (float)((celsius - FanCurveMath.MinTemp) / (FanCurveMath.MaxTemp - FanCurveMath.MinTemp) * plotWidth);

        private static float PlotY(float plotTop, float plotHeight, double percent) =>
            plotTop + plotHeight - (float)(percent / 100.0 * plotHeight);

        [Fact]
        public void PlaceLabel_AvoidsControlPointsInLiveScreenshotScenario()
        {
            const float plotLeft = 44f, plotTop = 16f, plotWidth = 280f, plotHeight = 200f;
            CurveObstacle[] obstacles =
            {
                new(PlotX(plotLeft, plotWidth, 40), PlotY(plotTop, plotHeight, 35), 13f),
                new(PlotX(plotLeft, plotWidth, 60), PlotY(plotTop, plotHeight, 50), 13f),
                new(PlotX(plotLeft, plotWidth, 80), PlotY(plotTop, plotHeight, 85), 13f),
                new(PlotX(plotLeft, plotWidth, 100), PlotY(plotTop, plotHeight, 100), 13f),
                new(PlotX(plotLeft, plotWidth, 57), PlotY(plotTop, plotHeight, 38), 12f),
            };

            CurveLabelRect placed = FanCurveMath.PlaceLabel(
                new CurveLabelAnchor(obstacles[4].X, obstacles[4].Y, 82f, 22f),
                new CurveLabelRect(plotLeft, plotTop, plotWidth, plotHeight),
                obstacles);

            AssertInsidePlotAndClear(placed, plotLeft, plotTop, plotWidth, plotHeight, obstacles);
        }

        [Fact]
        public void PlaceLabel_AvoidsTopRightCornerPointOverlap()
        {
            const float plotLeft = 44f, plotTop = 16f, plotWidth = 280f, plotHeight = 200f;
            CurveObstacle[] obstacles =
            {
                new(PlotX(plotLeft, plotWidth, 80), PlotY(plotTop, plotHeight, 85), 13f),
                new(PlotX(plotLeft, plotWidth, 100), PlotY(plotTop, plotHeight, 100), 13f),
            };

            CurveLabelRect placed = FanCurveMath.PlaceLabel(
                new CurveLabelAnchor(obstacles[1].X, obstacles[1].Y, 90f, 22f),
                new CurveLabelRect(plotLeft, plotTop, plotWidth, plotHeight),
                obstacles);

            AssertInsidePlotAndClear(placed, plotLeft, plotTop, plotWidth, plotHeight, obstacles);
        }

        [Fact]
        public void PlaceLabel_AvoidsBottomLeftCornerPointOverlap()
        {
            const float plotLeft = 44f, plotTop = 16f, plotWidth = 280f, plotHeight = 200f;
            CurveObstacle[] obstacles =
            {
                new(PlotX(plotLeft, plotWidth, 30), PlotY(plotTop, plotHeight, 0), 13f),
            };

            CurveLabelRect placed = FanCurveMath.PlaceLabel(
                new CurveLabelAnchor(obstacles[0].X, obstacles[0].Y, 82f, 22f),
                new CurveLabelRect(plotLeft, plotTop, plotWidth, plotHeight),
                obstacles);

            AssertInsidePlotAndClear(placed, plotLeft, plotTop, plotWidth, plotHeight, obstacles);
        }

        [Fact]
        public void PlaceLabel_SeparatesLiveBadgeFromActivePointBadge()
        {
            const float plotLeft = 44f, plotTop = 16f, plotWidth = 280f, plotHeight = 200f;
            CurveObstacle[] obstacles =
            {
                new(PlotX(plotLeft, plotWidth, 40), PlotY(plotTop, plotHeight, 35), 13f),
                new(PlotX(plotLeft, plotWidth, 60), PlotY(plotTop, plotHeight, 50), 13f),
                new(PlotX(plotLeft, plotWidth, 80), PlotY(plotTop, plotHeight, 85), 13f),
                new(PlotX(plotLeft, plotWidth, 100), PlotY(plotTop, plotHeight, 100), 13f),
                new(PlotX(plotLeft, plotWidth, 57), PlotY(plotTop, plotHeight, 38), 12f),
            };

            CurveLabelRect plotRect = new(plotLeft, plotTop, plotWidth, plotHeight);
            CurveLabelRect pointBadge = FanCurveMath.PlaceLabel(
                new CurveLabelAnchor(obstacles[1].X, obstacles[1].Y, 82f, 22f),
                plotRect,
                obstacles);

            CurveLabelRect liveBadge = FanCurveMath.PlaceLabel(
                new CurveLabelAnchor(obstacles[4].X, obstacles[4].Y, 82f, 22f),
                plotRect,
                obstacles,
                avoidRect: pointBadge);

            AssertInsidePlotAndClear(pointBadge, plotLeft, plotTop, plotWidth, plotHeight, obstacles);
            AssertInsidePlotAndClear(liveBadge, plotLeft, plotTop, plotWidth, plotHeight, obstacles);

            bool separated = pointBadge.Right <= liveBadge.Left + 0.01f
                || liveBadge.Right <= pointBadge.Left + 0.01f
                || pointBadge.Bottom <= liveBadge.Top + 0.01f
                || liveBadge.Bottom <= pointBadge.Top + 0.01f;
            Assert.True(separated, $"Expected badges not to overlap: point={pointBadge}, live={liveBadge}");
        }

        [Fact]
        public void NativeMethods_InputStructMatchesWin32X64Size()
        {
            int expectedBytes = IntPtr.Size == 8 ? 40 : 28;
            Assert.Equal(expectedBytes, Marshal.SizeOf<NativeMethods.Input>());
        }

        [Fact]
        public void TouchpadTracker_AllowsRapidOppositeHardwareTransitionsDuringOsdWindow()
        {
            double nowMs = 1000.0;
            var tracker = new TouchpadTransitionTracker(() => nowMs);

            // Initial UI/hotkey turn-off at t = 1000ms (OSD animation is ~1940ms long)
            tracker.RecordExplicitSet(false, shortcutDispatched: true);

            // Same-state EC echo 100ms later is suppressed so it does not double-trigger
            nowMs = 1100.0;
            Assert.Equal(
                HardwareTouchpadAction.IgnoreSameStateEcho,
                tracker.EvaluateHardwareStateChange(false, currentPtpState: false));

            // Opposite hardware event 150ms later (well inside OSD animation!) must apply immediately
            nowMs = 1150.0;
            Assert.Equal(
                HardwareTouchpadAction.ApplyWithShortcut,
                tracker.EvaluateHardwareStateChange(true, currentPtpState: false));

            // And another opposite flip 200ms later applies immediately too
            nowMs = 1350.0;
            Assert.Equal(
                HardwareTouchpadAction.ApplyWithShortcut,
                tracker.EvaluateHardwareStateChange(false, currentPtpState: true));
        }

        [Fact]
        public void TouchpadTracker_PreventsDoubleToggleWhenHardwareShortcutPrecedesAcpiEvent()
        {
            double nowMs = 1000.0;
            var tracker = new TouchpadTransitionTracker(() => nowMs);

            tracker.RecordHardwareShortcutKeyDown(previousPtpState: true);
            nowMs = 1030.0;
            // EC reports disabled while PTP registry hasn't flushed yet: do NOT emit a second Ctrl+Win+F24
            Assert.Equal(
                HardwareTouchpadAction.ApplyWithoutShortcut,
                tracker.EvaluateHardwareStateChange(false, currentPtpState: true));

            nowMs = 1040.0;
            tracker.RecordHardwareShortcutKeyUp();
            Assert.Equal(true, tracker.ConsumePreShortcutPtpState());
            Assert.Null(tracker.ConsumePreShortcutPtpState());

            // Subsequent ACPI 259 arriving 45ms later must not toggle back
            nowMs = 1085.0;
            Assert.False(tracker.CanToggleFromHotkey());
        }

        [Fact]
        public void TouchpadTracker_DeduplicatesSimultaneousHotkeysAndAllowsRapidRetoggle()
        {
            double nowMs = 1000.0;
            var tracker = new TouchpadTransitionTracker(() => nowMs);

            Assert.True(tracker.CanToggleFromHotkey());
            tracker.RecordExplicitSet(false, shortcutDispatched: true);

            // Simultaneous duplicate hotkey events from ACPI/WndProc are deduplicated
            nowMs = 1050.0;
            Assert.False(tracker.CanToggleFromHotkey());
            nowMs = 1280.0;
            Assert.False(tracker.CanToggleFromHotkey());

            // User's next deliberate press after 300ms works immediately without waiting for 1.9s OSD animation
            nowMs = 1320.0;
            Assert.True(tracker.CanToggleFromHotkey());
            Assert.False(tracker.ResolveState(rawState: true, () => true));
            tracker.RecordExplicitSet(true, shortcutDispatched: true);

            nowMs = 1400.0;
            Assert.True(tracker.ResolveState(rawState: false, () => false));
            Assert.True(tracker.ResolveState(rawState: true, () => false));
        }

        [Fact]
        public void DeviceEnableStrategy_SkipsPhantomAndAlreadyMatchingDevicesWithoutSpawningProcesses()
        {
            int nativeCalls = 0, pnpUtilCalls = 0, psCalls = 0;

            bool phantomResult = SystemPreferences.ApplyDeviceEnableStrategy(
                enable: false,
                new DeviceEnableOperations
                {
                    ReadState = () => DevNodeState.NotPresent,
                    ApplyNative = () => nativeCalls++,
                    RunPnpUtil = () => pnpUtilCalls++,
                    RunPowerShell = () => psCalls++
                });
            Assert.False(phantomResult);
            Assert.Equal(0, nativeCalls);
            Assert.Equal(0, pnpUtilCalls);
            Assert.Equal(0, psCalls);

            bool alreadyDisabled = SystemPreferences.ApplyDeviceEnableStrategy(
                enable: false,
                new DeviceEnableOperations
                {
                    ReadState = () => DevNodeState.Disabled,
                    ApplyNative = () => nativeCalls++,
                    RunPnpUtil = () => pnpUtilCalls++,
                    RunPowerShell = () => psCalls++
                });
            Assert.True(alreadyDisabled);
            Assert.Equal(0, nativeCalls);
            Assert.Equal(0, pnpUtilCalls);
            Assert.Equal(0, psCalls);
        }

        [Fact]
        public void DeviceEnableStrategy_FallsBackProgressivelyAndSkipsProcessesWhenNativeSucceeds()
        {
            // Native SetupAPI succeeds immediately -> zero child processes spawned
            DevNodeState state1 = DevNodeState.Enabled;
            int n1 = 0, u1 = 0, p1 = 0;
            bool r1 = SystemPreferences.ApplyDeviceEnableStrategy(
                enable: false,
                new DeviceEnableOperations
                {
                    ReadState = () => state1,
                    ApplyNative = () => { n1++; state1 = DevNodeState.Disabled; },
                    RunPnpUtil = () => { u1++; state1 = DevNodeState.Disabled; },
                    RunPowerShell = () => { p1++; state1 = DevNodeState.Disabled; }
                });
            Assert.True(r1);
            Assert.Equal((1, 0, 0), (n1, u1, p1));

            // Native fails, pnputil succeeds -> PowerShell skipped
            DevNodeState state2 = DevNodeState.Disabled;
            int n2 = 0, u2 = 0, p2 = 0;
            bool r2 = SystemPreferences.ApplyDeviceEnableStrategy(
                enable: true,
                new DeviceEnableOperations
                {
                    ReadState = () => state2,
                    ApplyNative = () => n2++,
                    RunPnpUtil = () => { u2++; state2 = DevNodeState.Enabled; },
                    RunPowerShell = () => { p2++; state2 = DevNodeState.Enabled; }
                });
            Assert.True(r2);
            Assert.Equal((1, 1, 0), (n2, u2, p2));

            // Native + pnputil fail, PowerShell succeeds
            DevNodeState state3 = DevNodeState.Enabled;
            int n3 = 0, u3 = 0, p3 = 0;
            bool r3 = SystemPreferences.ApplyDeviceEnableStrategy(
                enable: false,
                new DeviceEnableOperations
                {
                    ReadState = () => state3,
                    ApplyNative = () => n3++,
                    RunPnpUtil = () => u3++,
                    RunPowerShell = () => { p3++; state3 = DevNodeState.Disabled; }
                });
            Assert.True(r3);
            Assert.Equal((1, 1, 1), (n3, u3, p3));

            // All attempts fail
            DevNodeState state4 = DevNodeState.Enabled;
            int n4 = 0, u4 = 0, p4 = 0;
            bool r4 = SystemPreferences.ApplyDeviceEnableStrategy(
                enable: false,
                new DeviceEnableOperations
                {
                    ReadState = () => state4,
                    ApplyNative = () => n4++,
                    RunPnpUtil = () => u4++,
                    RunPowerShell = () => p4++
                });
            Assert.False(r4);
            Assert.Equal((1, 1, 1), (n4, u4, p4));
        }

        [Fact]
        public void DeviceEnableStrategy_ClearsStaleDisabledConfigFlagOnPhantomCameraDuringEnable()
        {
            // Phantom device that still carries CONFIGFLAG_DISABLED (ConfigFlags = 1) is already disabled
            int n0 = 0, u0 = 0, p0 = 0;
            bool alreadyOff = SystemPreferences.ApplyDeviceEnableStrategy(
                enable: false,
                new DeviceEnableOperations
                {
                    ReadState = () => DevNodeState.DisabledNotPresent,
                    ApplyNative = () => n0++,
                    RunPnpUtil = () => u0++,
                    RunPowerShell = () => p0++
                });
            Assert.True(alreadyOff);
            Assert.Equal((0, 0, 0), (n0, u0, p0));

            // Enabling clears stale ConfigFlags = 1 natively and stops without spawning processes
            DevNodeState state1 = DevNodeState.DisabledNotPresent;
            int n1 = 0, u1 = 0, p1 = 0;
            bool clearedNatively = SystemPreferences.ApplyDeviceEnableStrategy(
                enable: true,
                new DeviceEnableOperations
                {
                    ReadState = () => state1,
                    ApplyNative = () => { n1++; state1 = DevNodeState.NotPresent; },
                    RunPnpUtil = () => u1++,
                    RunPowerShell = () => p1++
                });
            Assert.True(clearedNatively);
            Assert.Equal((1, 0, 0), (n1, u1, p1));

            // If native SetupAPI leaves ConfigFlags = 1 intact, fallback reaches pnputil until cleared
            DevNodeState state2 = DevNodeState.DisabledNotPresent;
            int n2 = 0, u2 = 0, p2 = 0;
            bool clearedViaPnpUtil = SystemPreferences.ApplyDeviceEnableStrategy(
                enable: true,
                new DeviceEnableOperations
                {
                    ReadState = () => state2,
                    ApplyNative = () => n2++,
                    RunPnpUtil = () => { u2++; state2 = DevNodeState.Enabled; },
                    RunPowerShell = () => p2++
                });
            Assert.True(clearedViaPnpUtil);
            Assert.Equal((1, 1, 0), (n2, u2, p2));
        }

        [Fact]
        public void CameraEcSync_SkipsCommand34OnHardwareEventsAndWhenEcAlreadyMatches()
        {
            Assert.False(SystemPreferences.ShouldWriteCameraEcPower(CameraEcSyncMode.SkipEcPowerSwitch, true, false));
            Assert.False(SystemPreferences.ShouldWriteCameraEcPower(CameraEcSyncMode.SkipEcPowerSwitch, false, true));
            Assert.False(SystemPreferences.ShouldWriteCameraEcPower(CameraEcSyncMode.SyncEcPowerSwitch, true, true));
            Assert.False(SystemPreferences.ShouldWriteCameraEcPower(CameraEcSyncMode.SyncEcPowerSwitch, false, false));

            Assert.True(SystemPreferences.ShouldWriteCameraEcPower(CameraEcSyncMode.SyncEcPowerSwitch, true, false));
            Assert.True(SystemPreferences.ShouldWriteCameraEcPower(CameraEcSyncMode.SyncEcPowerSwitch, false, true));
            Assert.True(SystemPreferences.ShouldWriteCameraEcPower(CameraEcSyncMode.SyncEcPowerSwitch, true, null));
        }

        [Fact]
        public void SimulatedHardware_GetFanTelemetryTracksModeChanges()
        {
            var sim = new SimulatedClevoHardwareService();
            FanTelemetrySnapshot autoTelemetry = sim.GetFanTelemetry();

            Assert.False(autoTelemetry.HasThirdFan);
            Assert.InRange(autoTelemetry.CpuFan.remote, 30, 100);
            Assert.InRange(autoTelemetry.Gpu1Fan.remote, 30, 100);
            Assert.InRange(autoTelemetry.CpuFan.percent, 20, 100);
            Assert.True(autoTelemetry.CpuFan.rpm > 0);
            Assert.True(autoTelemetry.Gpu1Fan.rpm > 0);

            sim.SetFanMode(Fan.Mode.Max);
            FanTelemetrySnapshot maxTelemetry = sim.GetFanTelemetry();

            Assert.Equal(100, maxTelemetry.CpuFan.percent);
            Assert.Equal(100, maxTelemetry.Gpu1Fan.percent);
            Assert.Equal(5200, maxTelemetry.CpuFan.rpm);
            Assert.Equal(5100, maxTelemetry.Gpu1Fan.rpm);
            Assert.True(maxTelemetry.CpuFan.rpm >= autoTelemetry.CpuFan.rpm);
            Assert.True(maxTelemetry.Gpu1Fan.rpm >= autoTelemetry.Gpu1Fan.rpm);
        }

        [Fact]
        public void Touchpad_ComputeStartupRestorePlan_AlwaysResyncsEcAndOnlySendsShortcutOnPtpMismatch()
        {
            TouchpadStartupPlan ecLost = Touchpad.ComputeStartupRestorePlan(
                savedEnabled: false,
                windowsPtpEnabled: false,
                ecEnabled: true);
            Assert.True(ecLost.ShouldSyncEc);
            Assert.False(ecLost.ShouldDispatchShortcut);
            Assert.False(ecLost.TargetState);

            TouchpadStartupPlan bothReset = Touchpad.ComputeStartupRestorePlan(
                savedEnabled: false,
                windowsPtpEnabled: true,
                ecEnabled: true);
            Assert.True(bothReset.ShouldSyncEc);
            Assert.True(bothReset.ShouldDispatchShortcut);
            Assert.False(bothReset.TargetState);

            TouchpadStartupPlan freshBoot = Touchpad.ComputeStartupRestorePlan(
                savedEnabled: null,
                windowsPtpEnabled: false,
                ecEnabled: true);
            Assert.True(freshBoot.ShouldSyncEc);
            Assert.False(freshBoot.ShouldDispatchShortcut);
            Assert.False(freshBoot.TargetState);
        }

        [Fact]
        public void CameraRestore_RestoresWhenEcPowerOrUsbCameraReappearedAfterColdBoot()
        {
            Assert.True(SystemPreferences.ShouldRestoreCameraState(
                desired: false,
                currentWindowsState: false,
                currentEcPower: true,
                hasPresentCameraDevice: true));

            Assert.False(SystemPreferences.ShouldRestoreCameraState(
                desired: false,
                currentWindowsState: false,
                currentEcPower: false,
                hasPresentCameraDevice: false));

            Assert.False(SystemPreferences.ShouldRestoreCameraState(
                desired: true,
                currentWindowsState: true,
                currentEcPower: true,
                hasPresentCameraDevice: true));
        }

        [Fact]
        public void MicrophoneState_RespectsDeniedConsentEvenWhenAudioEndpointUnmutedOnBoot()
        {
            Assert.False(SystemPreferences.ResolveEffectiveMicrophoneState(
                endpointMuted: false,
                consentDenied: true,
                ecMuted: false));

            Assert.False(SystemPreferences.ResolveEffectiveMicrophoneState(
                endpointMuted: true,
                consentDenied: false,
                ecMuted: false));

            Assert.True(SystemPreferences.ResolveEffectiveMicrophoneState(
                endpointMuted: false,
                consentDenied: false,
                ecMuted: false));

            Assert.False(SystemPreferences.ResolveEffectiveMicrophoneState(
                endpointMuted: null,
                consentDenied: false,
                ecMuted: true));
        }

        [Fact]
        public void SimulatedHardware_HideSimulatedMarkersRemovesSuffixes()
        {
            var defaultSim = new SimulatedClevoHardwareService();
            SystemControlSnapshot defaultSys = defaultSim.GetSystemControlSnapshot();
            SystemInfoSnapshot defaultInfo = defaultSim.GetSystemInfo();

            Assert.StartsWith("Intel Core i7-13700H (", defaultSys.CpuModel, StringComparison.Ordinal);
            Assert.StartsWith("NVIDIA GeForce RTX 4060 Laptop GPU (", defaultSys.GpuModel, StringComparison.Ordinal);
            Assert.Equal("1.07.09-SIM", defaultInfo.EcVersion);

            var cleanSim = new SimulatedClevoHardwareService(hideSimulatedMarkers: true);
            SystemControlSnapshot cleanSys = cleanSim.GetSystemControlSnapshot();
            SystemInfoSnapshot cleanInfo = cleanSim.GetSystemInfo();

            Assert.Equal("Intel Core i7-13700H", cleanSys.CpuModel);
            Assert.Equal("NVIDIA GeForce RTX 4060 Laptop GPU", cleanSys.GpuModel);
            Assert.Equal("Intel Core i7-13700H", cleanInfo.CpuName);
            Assert.Equal("NVIDIA GeForce RTX 4060 Laptop GPU", cleanInfo.GpuName);
            Assert.Equal("1.07.09", cleanInfo.EcVersion);
        }

        [Fact]
        public void AcpiDriverInstaller_ExpandKernelServiceImagePath_HandlesAllWindowsDriverFormats()
        {
            const string winDir = @"C:\Windows";

            Assert.Equal(
                @"C:\Windows\System32\drivers\AcpiBridge.sys",
                AcpiDriverInstaller.ExpandKernelServiceImagePath(@"\SystemRoot\System32\drivers\AcpiBridge.sys", winDir));
            Assert.Equal(
                @"C:\Windows\System32\DriverStore\FileRepository\acpibridge.inf_amd64_1234\AcpiBridge.sys",
                AcpiDriverInstaller.ExpandKernelServiceImagePath(@"System32\DriverStore\FileRepository\acpibridge.inf_amd64_1234\AcpiBridge.sys", winDir));
            Assert.Equal(
                @"C:\Windows\System32\drivers\AcpiBridge.sys",
                AcpiDriverInstaller.ExpandKernelServiceImagePath(@"\??\C:\Windows\System32\drivers\AcpiBridge.sys", winDir));
            Assert.Equal(
                @"C:\Windows\System32\drivers\AcpiBridge.sys",
                AcpiDriverInstaller.ExpandKernelServiceImagePath(@"%SystemRoot%\System32\drivers\AcpiBridge.sys", winDir));
            Assert.Null(AcpiDriverInstaller.ExpandKernelServiceImagePath("   ", winDir));
        }

        [Fact]
        public void AcpiDriverInstaller_IsUnderSystemDriverDirectory_AllowsDriversAndDriverStoreOnly()
        {
            const string sysDir = @"C:\Windows\System32";

            Assert.True(AcpiDriverInstaller.IsUnderSystemDriverDirectory(
                @"C:\Windows\System32\drivers\AcpiBridge.sys", sysDir));
            Assert.True(AcpiDriverInstaller.IsUnderSystemDriverDirectory(
                @"C:\Windows\System32\DriverStore\FileRepository\acpibridge.inf_amd64_1234\AcpiBridge.sys", sysDir));
            Assert.False(AcpiDriverInstaller.IsUnderSystemDriverDirectory(
                @"C:\Temp\AcpiBridge.sys", sysDir));
            Assert.False(AcpiDriverInstaller.IsUnderSystemDriverDirectory(
                @"C:\Windows\System32\drivers\..\..\Temp\AcpiBridge.sys", sysDir));
            Assert.False(AcpiDriverInstaller.IsUnderSystemDriverDirectory(
                @"C:\Windows\System32\drivers_evil\AcpiBridge.sys", sysDir));
        }

        [Fact]
        public void AcpiDriverInstaller_IsSafeDriverClassSubkey_ValidatesGuidAndIndexOnly()
        {
            Assert.True(AcpiDriverInstaller.IsSafeDriverClassSubkey(@"{4d36e97d-e325-11ce-bfc1-08002be10318}\0048"));
            Assert.False(AcpiDriverInstaller.IsSafeDriverClassSubkey(null!));
            Assert.False(AcpiDriverInstaller.IsSafeDriverClassSubkey(""));
            Assert.False(AcpiDriverInstaller.IsSafeDriverClassSubkey(@"..\Services\AcpiBridge"));
            Assert.False(AcpiDriverInstaller.IsSafeDriverClassSubkey(@"{4d36e97d-e325-11ce-bfc1-08002be10318}\0048\extra"));
            Assert.False(AcpiDriverInstaller.IsSafeDriverClassSubkey(@"{4d36e97d-e325-11ce-bfc1-08002be10318}\abcd"));
        }

        [Fact]
        public void AppLogger_WritesCrashLogToAppBaseDirectory()
        {
            string expectedPath = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                "crash.txt");
            bool existedBefore = File.Exists(expectedPath);
            string marker = $"AppLoggerTest_{Guid.NewGuid():N}";

            try
            {
                string loggedPath = AppLogger.Log(marker, new InvalidOperationException("unit-test"));
                Assert.Equal(expectedPath, loggedPath, ignoreCase: true);
                Assert.True(File.Exists(loggedPath));
                Assert.Contains(marker, File.ReadAllText(loggedPath), StringComparison.Ordinal);
            }
            finally
            {
                if (!existedBefore && File.Exists(expectedPath))
                {
                    File.Delete(expectedPath);
                }
            }
        }

        [Fact]
        public void HardwareDetector_FormatLaptopModel_IncludesVendorWithoutDuplicating()
        {
            Assert.Equal("Acer Aspire A715-59G", HardwareDetector.FormatLaptopModel("Acer", "Aspire A715-59G", "RTH"));
            Assert.Equal("Colorful X15 XS", HardwareDetector.FormatLaptopModel("Colorful", "X15 XS", ""));
            Assert.Equal("CLEVO NP50PNJ", HardwareDetector.FormatLaptopModel("CLEVO CO.", "NP50PNJ", ""));
            Assert.Equal("Gigabyte G5 KE", HardwareDetector.FormatLaptopModel("Gigabyte Technology Co., Ltd.", "G5 KE", ""));
            Assert.Equal("Acer Nitro 5", HardwareDetector.FormatLaptopModel("Acer", "Acer Nitro 5", ""));
            Assert.Equal("NH55RDQ", HardwareDetector.FormatLaptopModel("System manufacturer", "To be filled by O.E.M.", "NH55RDQ"));
            Assert.Equal(string.Empty, HardwareDetector.FormatLaptopModel("Default string", "Default string", "Default string"));
        }

        [Fact]
        public void GpuUsageMonitor_ParsesDevicePowerStatesAndResolvesIdleVsPowerSaver()
        {
            byte[] d0Buf = new byte[8];
            BitConverter.TryWriteBytes(d0Buf.AsSpan(4, 4), 1);
            byte[] d3Buf = new byte[8];
            BitConverter.TryWriteBytes(d3Buf.AsSpan(4, 4), 4);

            Assert.Equal(1, GpuUsageMonitor.ParsePowerDataDeviceState(d0Buf));
            Assert.Equal(4, GpuUsageMonitor.ParsePowerDataDeviceState(d3Buf));
            Assert.Equal(0, GpuUsageMonitor.ParsePowerDataDeviceState(new byte[4]));

            Assert.False(GpuUsageMonitor.IsSleepingPowerState(0));
            Assert.False(GpuUsageMonitor.IsSleepingPowerState(1));
            Assert.True(GpuUsageMonitor.IsSleepingPowerState(2));
            Assert.True(GpuUsageMonitor.IsSleepingPowerState(3));
            Assert.True(GpuUsageMonitor.IsSleepingPowerState(4));
            Assert.False(GpuUsageMonitor.IsSleepingPowerState(5));

            var igpu = new GpuAdapterInfo("Intel(R) UHD Graphics", 0x8086, 128UL * 1024 * 1024, 0x1205BUL);
            var dgpu = new GpuAdapterInfo("NVIDIA GeForce RTX 3050 6GB Laptop GPU", 0x10DE, 6002UL * 1024 * 1024, 0xB47F665UL);
            var usage = new Dictionary<ulong, double> { [igpu.LuidKey] = 15.0, [dgpu.LuidKey] = 42.0 };

            var sleeping = GpuUsageMonitor.ResolveGpuStatus(
                new[] { igpu, dgpu }, usage,
                gpuMuxSupported: false, gpuMuxDiscreteOnly: false,
                nvidiaPresentHint: true, gpuModelHint: dgpu.Description,
                powerSaverActive: false, dedicatedSleeping: true);
            Assert.True(sleeping.IsDedicatedSleeping);
            Assert.False(sleeping.IsDedicatedDisabled);
            Assert.Equal(0.0, sleeping.DedicatedUsagePercent);
            Assert.Equal(15.0, sleeping.IntegratedUsagePercent);

            var powerSaver = GpuUsageMonitor.ResolveGpuStatus(
                new[] { igpu, dgpu }, usage,
                gpuMuxSupported: false, gpuMuxDiscreteOnly: false,
                nvidiaPresentHint: true, gpuModelHint: dgpu.Description,
                powerSaverActive: true, dedicatedSleeping: true);
            Assert.True(powerSaver.IsDedicatedDisabled);
            Assert.False(powerSaver.IsDedicatedSleeping);
        }

        [Fact]
        public void AcpiDriverTrust_VerifiesWindowsCatalogAndEmbeddedSignedDriversAndRejectsUnsigned()
        {
            string catalogSignedInbox = Path.Combine(Environment.SystemDirectory, @"drivers\acpi.sys");
            Assert.True(File.Exists(catalogSignedInbox), $"Expected inbox driver at {catalogSignedInbox}");
            Assert.True(AcpiDriverTrust.VerifyWindowsDriverTrust(catalogSignedInbox));

            string embeddedSigned = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AcpiBridge", "AcpiBridge.sys");
            Assert.True(File.Exists(embeddedSigned), $"Expected bundled driver at {embeddedSigned}");
            Assert.True(AcpiDriverTrust.VerifyWindowsDriverTrust(embeddedSigned));

            string unsignedTemp = Path.Combine(Path.GetTempPath(), $"unsigned_driver_test_{Guid.NewGuid():N}.sys");
            try
            {
                File.WriteAllBytes(unsignedTemp, new byte[] { 0x4D, 0x5A, 0x90, 0x00 });
                Assert.False(AcpiDriverTrust.VerifyWindowsDriverTrust(unsignedTemp));
            }
            finally
            {
                if (File.Exists(unsignedTemp))
                {
                    File.Delete(unsignedTemp);
                }
            }
        }

        [Fact]
        public void AppPreferencesStore_ResolveThemePreference_DefaultsToSystemAutoDetect()
        {
            Assert.Equal(AppThemePreference.System, AppPreferencesStore.ResolveThemePreference(null));
            Assert.Equal(AppThemePreference.System, AppPreferencesStore.ResolveThemePreference(-1));
            Assert.Equal(AppThemePreference.System, AppPreferencesStore.ResolveThemePreference(99));
            Assert.Equal(AppThemePreference.DarkMica, AppPreferencesStore.ResolveThemePreference((int)AppThemePreference.DarkMica));
            Assert.Equal(AppThemePreference.LightMica, AppPreferencesStore.ResolveThemePreference((int)AppThemePreference.LightMica));
        }

        [Fact]
        public void BatteryControl_ResolveEffectiveChargeStatus_PreservesSavedModeAndFlagsHardwareResync()
        {
            int hwDisabled = 0;
            BatteryChargeStatus recFromDisabledHw = BatteryControl.ResolveEffectiveChargeStatus(
                savedModeRaw: (int)BatteryChargeMode.Recommended,
                savedStartRaw: 70,
                savedStopRaw: 80,
                hwReadSucceeded: true,
                hwRawData: hwDisabled,
                out bool recResync);
            Assert.Equal(BatteryChargeMode.Recommended, recFromDisabledHw.Mode);
            Assert.True(recFromDisabledHw.Enabled);
            Assert.Equal(70, recFromDisabledHw.StartThreshold);
            Assert.Equal(80, recFromDisabledHw.StopThreshold);
            Assert.True(recResync);

            int hwCustomMatch = 1 | (60 << 8) | (85 << 16);
            BatteryChargeStatus customMatched = BatteryControl.ResolveEffectiveChargeStatus(
                savedModeRaw: (int)BatteryChargeMode.Custom,
                savedStartRaw: 60,
                savedStopRaw: 85,
                hwReadSucceeded: true,
                hwRawData: hwCustomMatch,
                out bool customResync);
            Assert.Equal(BatteryChargeMode.Custom, customMatched.Mode);
            Assert.Equal(60, customMatched.StartThreshold);
            Assert.Equal(85, customMatched.StopThreshold);
            Assert.False(customResync);

            BatteryChargeStatus maxKeepsCustomThresholds = BatteryControl.ResolveEffectiveChargeStatus(
                savedModeRaw: (int)BatteryChargeMode.Maximum,
                savedStartRaw: 60,
                savedStopRaw: 85,
                hwReadSucceeded: true,
                hwRawData: 0,
                out bool maxResync);
            Assert.Equal(BatteryChargeMode.Maximum, maxKeepsCustomThresholds.Mode);
            Assert.False(maxKeepsCustomThresholds.Enabled);
            Assert.Equal(60, maxKeepsCustomThresholds.StartThreshold);
            Assert.Equal(85, maxKeepsCustomThresholds.StopThreshold);
            Assert.False(maxResync);

            int hwRec = 1 | (70 << 8) | (80 << 16);
            BatteryChargeStatus noSavedFallsBackToHw = BatteryControl.ResolveEffectiveChargeStatus(
                savedModeRaw: null,
                savedStartRaw: null,
                savedStopRaw: null,
                hwReadSucceeded: true,
                hwRawData: hwRec,
                out bool noSavedResync);
            Assert.Equal(BatteryChargeMode.Recommended, noSavedFallsBackToHw.Mode);
            Assert.False(noSavedResync);
        }

        [Fact]
        public void Fan_ResolvePersistentFanMode_NeverPersistsMaxAndRestoresAutoOrCustom()
        {
            Assert.Equal(Fan.Mode.Auto, Fan.ResolvePersistentFanMode((int)Fan.Mode.Max, hasCustomCurve: false));
            Assert.Equal(Fan.Mode.Custom, Fan.ResolvePersistentFanMode((int)Fan.Mode.Max, hasCustomCurve: true));
            Assert.Equal(Fan.Mode.Auto, Fan.ResolvePersistentFanMode(null, hasCustomCurve: false));
            Assert.Equal(Fan.Mode.Custom, Fan.ResolvePersistentFanMode(null, hasCustomCurve: true));
            Assert.Equal(Fan.Mode.Auto, Fan.ResolvePersistentFanMode((int)Fan.Mode.Auto, hasCustomCurve: true));
            Assert.Equal(Fan.Mode.Custom, Fan.ResolvePersistentFanMode((int)Fan.Mode.Custom, hasCustomCurve: false));
            Assert.Equal(Fan.Mode.MaxQ, Fan.ResolvePersistentFanMode((int)Fan.Mode.MaxQ, hasCustomCurve: true));

            FanInfo original = new(42, 30, 62, 55, 82, 85);
            string serialized = Fan.SerializeCurve(original);
            FanInfo roundTripped = Fan.GetDefaultFanInfo();
            Assert.True(Fan.TryDeserializeCurve(serialized, ref roundTripped));
            Assert.Equal((42, 30, 62, 55, 82, 85), (roundTripped.T1, roundTripped.D1, roundTripped.T2, roundTripped.D2, roundTripped.T3, roundTripped.D3));
        }

        [Fact]
        public void SimulatedHardware_MaxFanToggleRestoresCustomOrAutoMode()
        {
            var sim = new SimulatedClevoHardwareService();

            sim.SetFanMode(Fan.Mode.Max);
            Assert.Equal(Fan.Mode.Max, sim.GetFanSnapshot().Mode);
            sim.ToggleAutoMaxFan();
            Assert.Equal(Fan.Mode.Auto, sim.GetFanSnapshot().Mode);

            var customCurve = new FanCurveData([42, 62, 78, 92], [30, 55, 85, 100]);
            sim.ApplyCustomFanCurves(customCurve, customCurve);
            Assert.Equal(Fan.Mode.Custom, sim.GetFanSnapshot().Mode);

            sim.SetFanMode(Fan.Mode.Max);
            Assert.Equal(Fan.Mode.Max, sim.GetFanSnapshot().Mode);
            sim.ToggleAutoMaxFan();
            Assert.Equal(Fan.Mode.Custom, sim.GetFanSnapshot().Mode);
        }
    }
}
