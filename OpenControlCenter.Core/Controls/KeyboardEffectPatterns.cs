#nullable enable
using System;
using OpenControlCenter.Services;

namespace OpenControlCenter.Controls
{
    internal readonly record struct EffectFrameSample(
        ClevoRgbColor Left,
        ClevoRgbColor Center,
        ClevoRgbColor Right,
        byte Brightness,
        bool IsMultiZone,
        bool UsesPwmBrightness,
        int PaletteIndex);

    /// <summary>Pure, time-indexed color and brightness math shared by the live software engine and Win2D preview.</summary>
    internal static class KeyboardEffectPatterns
    {
        private static readonly (byte R, byte G, byte B)[] RainbowStops =
        {
            (255, 0, 0),
            (255, 255, 0),
            (0, 255, 0),
            (0, 255, 255),
            (0, 0, 255),
            (255, 0, 255)
        };

        private static readonly (byte R, byte G, byte B)[] AuroraStops =
        {
            (0, 255, 140),
            (0, 210, 255),
            (140, 60, 255),
            (0, 230, 190)
        };

        private static readonly (byte R, byte G, byte B)[] RaindropStops =
        {
            (20, 110, 255),
            (0, 215, 255),
            (90, 175, 255),
            (0, 255, 210)
        };

        private static readonly ((byte R, byte G, byte B) Left, (byte R, byte G, byte B) Center, (byte R, byte G, byte B) Right)[] ColorShiftStates =
        {
            ((255, 0, 0), (0, 255, 0), (0, 0, 255)),
            ((0, 0, 255), (255, 0, 0), (0, 255, 0)),
            ((0, 255, 0), (0, 0, 255), (255, 0, 0))
        };

        private static readonly ((byte R, byte G, byte B) Left, (byte R, byte G, byte B) Center, (byte R, byte G, byte B) Right)[] DanceStates =
        {
            ((255, 0, 60), (255, 220, 0), (0, 140, 255)),
            ((0, 255, 220), (220, 0, 255), (40, 255, 60)),
            ((255, 110, 0), (0, 230, 255), (255, 0, 140)),
            ((80, 255, 0), (0, 90, 255), (255, 210, 0))
        };

        public static bool TrySample(
            KeyboardEffectPattern pattern,
            int durationMs,
            double elapsedMs,
            ClevoRgbColor baseColor,
            byte maxBrightness,
            out EffectFrameSample frame)
        {
            frame = default;
            switch (pattern)
            {
                case KeyboardEffectPattern.HardwareBreath:
                case KeyboardEffectPattern.SoftwareBreath:
                    frame = EvaluateBreath(durationMs, elapsedMs, baseColor, maxBrightness);
                    return true;
                case KeyboardEffectPattern.SoftwareColorfulBreath:
                    frame = EvaluateColorfulBreath(durationMs, elapsedMs, maxBrightness);
                    return true;
                case KeyboardEffectPattern.HardwareCycle:
                case KeyboardEffectPattern.SoftwareCycle:
                    frame = EvaluateCycle(durationMs, elapsedMs, maxBrightness);
                    return true;
                case KeyboardEffectPattern.SoftwareHeartbeat:
                    frame = EvaluateHeartbeat(durationMs, elapsedMs, baseColor, maxBrightness);
                    return true;
                case KeyboardEffectPattern.SoftwarePulsatingBlink:
                    frame = EvaluatePulsatingBlink(durationMs, elapsedMs, maxBrightness);
                    return true;
                case KeyboardEffectPattern.SoftwareColorWave:
                case KeyboardEffectPattern.HardwareWave:
                case KeyboardEffectPattern.IteWaveLeftRight:
                case KeyboardEffectPattern.IteWaveRightLeft:
                case KeyboardEffectPattern.IteWaveBottomTop:
                case KeyboardEffectPattern.IteWaveTopBottom:
                case KeyboardEffectPattern.IteRainbow:
                    frame = EvaluateColorWave(durationMs, elapsedMs, maxBrightness);
                    return true;
                case KeyboardEffectPattern.SoftwareColorShift:
                    frame = EvaluateColorShift(durationMs, elapsedMs, maxBrightness);
                    return true;
                default:
                    return TrySampleHardwarePreview(pattern, durationMs, elapsedMs, maxBrightness, out frame);
            }
        }

        private static bool TrySampleHardwarePreview(
            KeyboardEffectPattern pattern,
            int durationMs,
            double elapsedMs,
            byte maxBrightness,
            out EffectFrameSample frame)
        {
            switch (pattern)
            {
                case KeyboardEffectPattern.HardwareFlash:
                    frame = EvaluateHardwareFlash(durationMs, elapsedMs, maxBrightness);
                    return true;
                case KeyboardEffectPattern.HardwareDance:
                    frame = EvaluateHardwareDance(durationMs, elapsedMs, maxBrightness);
                    return true;
                case KeyboardEffectPattern.HardwareTempo:
                    frame = EvaluateHardwareTempo(durationMs, elapsedMs, maxBrightness);
                    return true;
                case KeyboardEffectPattern.HardwareRandom:
                    frame = EvaluateHardwareRandom(durationMs, elapsedMs, maxBrightness);
                    return true;
                case KeyboardEffectPattern.IteAurora:
                    frame = EvaluateAurora(durationMs, elapsedMs, maxBrightness);
                    return true;
                case KeyboardEffectPattern.IteRaindrop:
                case KeyboardEffectPattern.IteSpark:
                    frame = EvaluateTwinkle(pattern == KeyboardEffectPattern.IteRaindrop ? RaindropStops : RainbowStops, durationMs, elapsedMs, maxBrightness);
                    return true;
                case KeyboardEffectPattern.IteMarquee:
                    frame = EvaluateMarquee(durationMs, elapsedMs, maxBrightness);
                    return true;
                case KeyboardEffectPattern.IteReactive:
                case KeyboardEffectPattern.IteRipple:
                    frame = EvaluateRipple(durationMs, elapsedMs, maxBrightness);
                    return true;
                default:
                    frame = default;
                    return false;
            }
        }

        public static byte ScaleGammaBreath(double phase, byte maxBrightness)
        {
            if (maxBrightness == 0)
            {
                return 0;
            }

            double ease = 0.5 - 0.5 * Math.Cos(phase * Math.PI * 2.0);
            double perceived = Math.Pow(Math.Clamp(ease, 0.0, 1.0), 1.85);
            return (byte)Math.Clamp((int)Math.Round(perceived * maxBrightness), 0, maxBrightness);
        }

        private static EffectFrameSample EvaluateBreath(int durationMs, double elapsedMs, ClevoRgbColor baseColor, byte maxBrightness)
        {
            double cycle = Math.Max(200.0, durationMs * 2.0);
            double phase = WrapPositive(elapsedMs, cycle) / cycle;
            byte brightness = ScaleGammaBreath(phase, maxBrightness);
            return new EffectFrameSample(baseColor, baseColor, baseColor, brightness, false, true, 0);
        }

        private static EffectFrameSample EvaluateColorfulBreath(int durationMs, double elapsedMs, byte maxBrightness)
        {
            double cycle = Math.Max(200.0, durationMs * 2.0);
            double wrapped = WrapPositive(elapsedMs, cycle * RainbowStops.Length);
            int idx = (int)(wrapped / cycle) % RainbowStops.Length;
            double phase = (wrapped % cycle) / cycle;
            ClevoRgbColor color = ToColor(RainbowStops[idx]);
            return new EffectFrameSample(color, color, color, ScaleGammaBreath(phase, maxBrightness), false, true, idx);
        }

        private static EffectFrameSample EvaluateCycle(int durationMs, double elapsedMs, byte maxBrightness)
        {
            double step = Math.Max(100.0, durationMs);
            double pos = WrapPositive(elapsedMs, step * RainbowStops.Length);
            int from = (int)(pos / step) % RainbowStops.Length;
            int to = (from + 1) % RainbowStops.Length;
            double t = (pos % step) / step;
            ClevoRgbColor color = LerpRgb(RainbowStops[from], RainbowStops[to], t);
            return new EffectFrameSample(color, color, color, maxBrightness, false, false, from);
        }

        private static EffectFrameSample EvaluateHeartbeat(int durationMs, double elapsedMs, ClevoRgbColor baseColor, byte maxBrightness)
        {
            double cycle = Math.Max(600.0, durationMs * 1.1);
            double p = WrapPositive(elapsedMs, cycle) / cycle;
            double intensity = ComputeHeartbeatIntensity(p);
            double curved = intensity <= 0.0 ? 0.0 : Math.Pow(intensity, 1.35);
            byte brightness = ScaleLinearBrightness(curved, maxBrightness);
            return new EffectFrameSample(baseColor, baseColor, baseColor, brightness, false, true, 0);
        }

        private static double ComputeHeartbeatIntensity(double p)
        {
            if (p < 0.14)
            {
                return Math.Sin((p / 0.14) * Math.PI) * 0.35;
            }
            if (p < 0.22)
            {
                return 0.0;
            }
            if (p < 0.42)
            {
                return Math.Sin(((p - 0.22) / 0.20) * Math.PI);
            }
            return 0.0;
        }

        private static EffectFrameSample EvaluatePulsatingBlink(int durationMs, double elapsedMs, byte maxBrightness)
        {
            double segment = Math.Max(300.0, durationMs * 0.75);
            double wrapped = WrapPositive(elapsedMs, segment * RainbowStops.Length);
            int idx = (int)(wrapped / segment) % RainbowStops.Length;
            double p = (wrapped % segment) / segment;
            double intensity = ComputeBlinkIntensity(p);
            byte brightness = ScaleLinearBrightness(intensity, maxBrightness);
            ClevoRgbColor color = ToColor(RainbowStops[idx]);
            return new EffectFrameSample(color, color, color, brightness, false, true, idx);
        }

        private static double ComputeBlinkIntensity(double p)
        {
            if (p < 0.18)
            {
                return 0.5 - 0.5 * Math.Cos((p / 0.18) * Math.PI);
            }
            if (p < 0.38)
            {
                return 1.0;
            }
            if (p < 0.58)
            {
                return 0.5 + 0.5 * Math.Cos(((p - 0.38) / 0.20) * Math.PI);
            }
            return 0.0;
        }

        private static EffectFrameSample EvaluateColorWave(int durationMs, double elapsedMs, byte maxBrightness)
        {
            double step = Math.Max(100.0, durationMs);
            double stopPos = WrapPositive(elapsedMs, step * RainbowStops.Length) / step;
            ClevoRgbColor left = SampleStopsAt(RainbowStops, stopPos);
            ClevoRgbColor center = SampleStopsAt(RainbowStops, stopPos + 4.0);
            ClevoRgbColor right = SampleStopsAt(RainbowStops, stopPos + 2.0);
            return new EffectFrameSample(left, center, right, maxBrightness, true, false, 0);
        }

        private static EffectFrameSample EvaluateColorShift(int durationMs, double elapsedMs, byte maxBrightness)
        {
            double period = Math.Max(300.0, durationMs * 1.2);
            double wrapped = WrapPositive(elapsedMs, period * ColorShiftStates.Length);
            int from = (int)(wrapped / period) % ColorShiftStates.Length;
            int to = (from + 1) % ColorShiftStates.Length;
            double p = (wrapped % period) / period;
            double blend = p < 0.35 ? 0.0 : (p - 0.35) / 0.65;

            var a = ColorShiftStates[from];
            var b = ColorShiftStates[to];
            return new EffectFrameSample(
                LerpRgb(a.Left, b.Left, blend),
                LerpRgb(a.Center, b.Center, blend),
                LerpRgb(a.Right, b.Right, blend),
                maxBrightness,
                true,
                false,
                from);
        }

        private static EffectFrameSample EvaluateHardwareFlash(int durationMs, double elapsedMs, byte maxBrightness)
        {
            double segment = Math.Max(150.0, durationMs * 0.4);
            double wrapped = WrapPositive(elapsedMs, segment * RainbowStops.Length);
            int idx = (int)(wrapped / segment) % RainbowStops.Length;
            double p = (wrapped % segment) / segment;
            byte brightness = p < 0.5 ? maxBrightness : (byte)0;
            ClevoRgbColor color = ToColor(RainbowStops[idx]);
            return new EffectFrameSample(color, color, color, brightness, false, true, idx);
        }

        private static EffectFrameSample EvaluateHardwareDance(int durationMs, double elapsedMs, byte maxBrightness)
        {
            double step = Math.Max(150.0, durationMs * 0.35);
            double wrapped = WrapPositive(elapsedMs, step * DanceStates.Length);
            int idx = (int)(wrapped / step) % DanceStates.Length;
            var state = DanceStates[idx];
            return new EffectFrameSample(
                ToColor(state.Left),
                ToColor(state.Center),
                ToColor(state.Right),
                maxBrightness,
                true,
                false,
                idx);
        }

        private static EffectFrameSample EvaluateHardwareTempo(int durationMs, double elapsedMs, byte maxBrightness)
        {
            double beat = Math.Max(200.0, durationMs * 0.5);
            double wrapped = WrapPositive(elapsedMs, beat * RainbowStops.Length);
            int idx = (int)(wrapped / beat) % RainbowStops.Length;
            double p = (wrapped % beat) / beat;
            double pulse = 0.25 + 0.75 * Math.Pow(Math.Max(0.0, 1.0 - p), 1.5);
            byte brightness = ScaleLinearBrightness(pulse, maxBrightness);
            return new EffectFrameSample(
                ToColor(RainbowStops[idx]),
                ToColor(RainbowStops[(idx + 2) % RainbowStops.Length]),
                ToColor(RainbowStops[(idx + 4) % RainbowStops.Length]),
                brightness,
                true,
                false,
                idx);
        }

        private static EffectFrameSample EvaluateHardwareRandom(int durationMs, double elapsedMs, byte maxBrightness)
        {
            double step = Math.Max(180.0, durationMs * 0.6);
            uint stepIndex = (uint)Math.Floor(Math.Max(0.0, elapsedMs) / step);
            return new EffectFrameSample(
                SampleHashedHue(stepIndex, 1u),
                SampleHashedHue(stepIndex, 2u),
                SampleHashedHue(stepIndex, 3u),
                maxBrightness,
                true,
                false,
                (int)(stepIndex % RainbowStops.Length));
        }

        private static ClevoRgbColor SampleHashedHue(uint stepIndex, uint zoneSalt)
        {
            uint hash = (stepIndex * 2654435761u) ^ (zoneSalt * 2246822519u);
            double stopPos = (hash % 600u) / 100.0;
            return SampleStopsAt(RainbowStops, stopPos);
        }

        private static EffectFrameSample EvaluateAurora(int durationMs, double elapsedMs, byte maxBrightness)
        {
            double step = Math.Max(200.0, durationMs * 0.9);
            double stopPos = WrapPositive(elapsedMs, step * AuroraStops.Length) / step;
            return new EffectFrameSample(
                SampleStopsAt(AuroraStops, stopPos),
                SampleStopsAt(AuroraStops, stopPos + 1.0),
                SampleStopsAt(AuroraStops, stopPos + 2.2),
                maxBrightness,
                true,
                false,
                0);
        }

        private static EffectFrameSample EvaluateTwinkle((byte R, byte G, byte B)[] palette, int durationMs, double elapsedMs, byte maxBrightness)
        {
            double basePeriod = Math.Max(220.0, durationMs * 0.55);
            return new EffectFrameSample(
                SampleZoneSpark(palette, elapsedMs, basePeriod, 0),
                SampleZoneSpark(palette, elapsedMs, basePeriod * 1.31, 1),
                SampleZoneSpark(palette, elapsedMs, basePeriod * 1.73, 2),
                maxBrightness,
                true,
                false,
                0);
        }

        private static ClevoRgbColor SampleZoneSpark((byte R, byte G, byte B)[] palette, double elapsedMs, double periodMs, int zoneOffset)
        {
            double pos = WrapPositive(elapsedMs + zoneOffset * 310.0, periodMs * palette.Length);
            int idx = (int)(pos / periodMs) % palette.Length;
            double p = (pos % periodMs) / periodMs;
            double level = 0.15 + 0.85 * Math.Pow(Math.Max(0.0, Math.Sin(p * Math.PI)), 2.0);
            var c = palette[idx];
            return new ClevoRgbColor(
                (byte)Math.Clamp((int)Math.Round(c.R * level), 0, 255),
                (byte)Math.Clamp((int)Math.Round(c.G * level), 0, 255),
                (byte)Math.Clamp((int)Math.Round(c.B * level), 0, 255));
        }

        private static EffectFrameSample EvaluateMarquee(int durationMs, double elapsedMs, byte maxBrightness)
        {
            double step = Math.Max(140.0, durationMs * 0.35);
            double wrapped = WrapPositive(elapsedMs, step * 3.0 * RainbowStops.Length);
            int tick = (int)(wrapped / step);
            int activeZone = tick % 3;
            int hueIdx = (tick / 3) % RainbowStops.Length;
            var bright = RainbowStops[hueIdx];
            ClevoRgbColor active = ToColor(bright);
            var dim = new ClevoRgbColor((byte)(bright.R / 6), (byte)(bright.G / 6), (byte)(bright.B / 6));
            return new EffectFrameSample(
                activeZone == 0 ? active : dim,
                activeZone == 1 ? active : dim,
                activeZone == 2 ? active : dim,
                maxBrightness,
                true,
                false,
                hueIdx);
        }

        private static EffectFrameSample EvaluateRipple(int durationMs, double elapsedMs, byte maxBrightness)
        {
            double cycle = Math.Max(300.0, durationMs * 0.85);
            double wrapped = WrapPositive(elapsedMs, cycle * RainbowStops.Length);
            int hueIdx = (int)(wrapped / cycle) % RainbowStops.Length;
            double p = (wrapped % cycle) / cycle;
            var hue = RainbowStops[hueIdx];

            double centerWave = p < 0.45 ? Math.Sin((p / 0.45) * Math.PI) : 0.0;
            double outerWave = p >= 0.2 && p < 0.75 ? Math.Sin(((p - 0.2) / 0.55) * Math.PI) : 0.0;
            ClevoRgbColor center = ScaleColor(hue, 0.12 + 0.88 * centerWave);
            ClevoRgbColor outer = ScaleColor(hue, 0.12 + 0.88 * outerWave);
            return new EffectFrameSample(outer, center, outer, maxBrightness, true, false, hueIdx);
        }

        private static ClevoRgbColor SampleStopsAt((byte R, byte G, byte B)[] stops, double stopPos)
        {
            double wrapped = WrapPositive(stopPos, stops.Length);
            int from = (int)wrapped % stops.Length;
            int to = (from + 1) % stops.Length;
            double t = wrapped - Math.Floor(wrapped);
            return LerpRgb(stops[from], stops[to], t);
        }

        private static ClevoRgbColor LerpRgb((byte R, byte G, byte B) a, (byte R, byte G, byte B) b, double t) =>
            new(
                (byte)Math.Clamp((int)(a.R + (b.R - a.R) * t), 0, 255),
                (byte)Math.Clamp((int)(a.G + (b.G - a.G) * t), 0, 255),
                (byte)Math.Clamp((int)(a.B + (b.B - a.B) * t), 0, 255));

        private static ClevoRgbColor ScaleColor((byte R, byte G, byte B) c, double factor)
        {
            double clamped = Math.Clamp(factor, 0.0, 1.0);
            return new ClevoRgbColor(
                (byte)Math.Clamp((int)Math.Round(c.R * clamped), 0, 255),
                (byte)Math.Clamp((int)Math.Round(c.G * clamped), 0, 255),
                (byte)Math.Clamp((int)Math.Round(c.B * clamped), 0, 255));
        }

        private static ClevoRgbColor ToColor((byte R, byte G, byte B) c) => new(c.R, c.G, c.B);

        private static byte ScaleLinearBrightness(double factor, byte maxBrightness)
        {
            if (maxBrightness == 0 || factor <= 0.0)
            {
                return 0;
            }
            return (byte)Math.Clamp((int)Math.Round(Math.Clamp(factor, 0.0, 1.0) * maxBrightness), 0, maxBrightness);
        }

        private static double WrapPositive(double value, double modulus)
        {
            double rem = value % modulus;
            return rem < 0.0 ? rem + modulus : rem;
        }
    }
}
