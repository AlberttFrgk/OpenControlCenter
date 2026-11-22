#nullable enable
using System;
using System.Globalization;
using OpenControlCenter.Controls;

namespace OpenControlCenter.Services
{
    public readonly record struct CurveLabelRect(float Left, float Top, float Width, float Height)
    {
        public float Right => Left + Width;
        public float Bottom => Top + Height;
    }

    public readonly record struct CurveLabelAnchor(float X, float Y, float Width, float Height);

    public readonly record struct CurveObstacle(float X, float Y, float Radius);

    public static class FanCurveMath
    {
        public const int PointCount = 4;
        public const int MinTemp = 30;
        public const int MaxTemp = 100;

        private const float LabelTopBleed = 10f;
        private const float LabelGap = 14f;
        private const float LabelFarGap = 24f;
        private const float LabelAvoidMargin = 4f;

        public static FanCurveData ClampCurve(int[] rawTemps, byte[] rawDuties)
        {
            var temps = new int[PointCount];
            var duties = new byte[PointCount];

            int[] sourceTemps = rawTemps is { Length: >= PointCount }
                ? rawTemps
                : new[] { 40, 60, 80, 100 };
            byte[] sourceDuties = rawDuties is { Length: >= PointCount }
                ? rawDuties
                : new byte[] { 35, 50, 85, 100 };

            for (int i = 0; i < PointCount; i++)
            {
                int minAllowed = MinTemp + i;
                int maxAllowed = MaxTemp - (PointCount - 1 - i);
                int t = Math.Max(minAllowed, Math.Min(maxAllowed, sourceTemps[i]));
                if (i > 0 && t <= temps[i - 1])
                {
                    t = Math.Min(maxAllowed, temps[i - 1] + 1);
                }
                temps[i] = t;

                byte d = Math.Min((byte)100, sourceDuties[i]);
                if (i > 0 && d < duties[i - 1])
                {
                    d = duties[i - 1];
                }
                duties[i] = d;
            }

            for (int i = PointCount - 2; i >= 0; i--)
            {
                if (temps[i] >= temps[i + 1])
                {
                    temps[i] = Math.Max(MinTemp + i, temps[i + 1] - 1);
                }
            }

            return new FanCurveData(temps, duties);
        }

        public static FanCurveData FromFanInfo(FanInfo info)
        {
            return ClampCurve(
                new[]
                {
                    info.T1 > 0 ? info.T1 : 40,
                    info.T2 > 0 ? info.T2 : 60,
                    info.T3 > 0 ? info.T3 : 80,
                    info.T4 > 0 ? info.T4 : 100
                },
                new[]
                {
                    info.D1 > 0 ? info.D1 : (byte)35,
                    info.D2 > 0 ? info.D2 : (byte)50,
                    info.D3 > 0 ? info.D3 : (byte)85,
                    info.D4 > 0 ? info.D4 : (byte)100
                });
        }

        public static FanInfo ToFanInfo(FanCurveData curve, int rpm = 0, int remote = 0, int percent = 0)
        {
            FanCurveData clamped = ClampCurve(curve.Temps, curve.Duties);
            return new FanInfo
            {
                T1 = (byte)clamped.Temps[0],
                T2 = (byte)clamped.Temps[1],
                T3 = (byte)clamped.Temps[2],
                T4 = (byte)clamped.Temps[3],
                D1 = clamped.Duties[0],
                D2 = clamped.Duties[1],
                D3 = clamped.Duties[2],
                D4 = clamped.Duties[3],
                rpm = rpm,
                remote = remote,
                percent = percent
            };
        }

        public static int EvaluateDuty(FanCurveData curve, double tempC)
        {
            FanCurveData clamped = ClampCurve(curve.Temps, curve.Duties);
            if (tempC <= clamped.Temps[0]) return clamped.Duties[0];
            if (tempC >= clamped.Temps[PointCount - 1]) return clamped.Duties[PointCount - 1];

            for (int i = 0; i < PointCount - 1; i++)
            {
                int t0 = clamped.Temps[i];
                int t1 = clamped.Temps[i + 1];
                if (tempC <= t1)
                {
                    double frac = (tempC - t0) / Math.Max(1, t1 - t0);
                    double duty = clamped.Duties[i] + frac * (clamped.Duties[i + 1] - clamped.Duties[i]);
                    return (int)Math.Round(duty);
                }
            }

            return clamped.Duties[PointCount - 1];
        }

        public static CurveLabelRect PlaceLabel(
            CurveLabelAnchor anchor,
            CurveLabelRect plot,
            ReadOnlySpan<CurveObstacle> obstacles,
            CurveLabelRect? avoidRect = null)
        {
            float width = MathF.Min(MathF.Max(0f, anchor.Width), MathF.Max(0f, plot.Width));
            float height = MathF.Min(MathF.Max(0f, anchor.Height), MathF.Max(0f, plot.Height + LabelTopBleed));
            if (width <= 0f || height <= 0f)
            {
                return new CurveLabelRect(plot.Left, plot.Top, 0f, 0f);
            }

            float minLeft = plot.Left;
            float maxLeft = MathF.Max(minLeft, plot.Right - width);
            float minTop = plot.Top - LabelTopBleed;
            float maxTop = MathF.Max(minTop, plot.Bottom - height);

            Span<(float X, float Y)> candidates = stackalloc (float, float)[]
            {
                (anchor.X - width * 0.5f, anchor.Y - LabelGap - height),
                (anchor.X - width * 0.5f, anchor.Y + LabelGap),
                (anchor.X - LabelGap - width, anchor.Y - height * 0.5f),
                (anchor.X + LabelGap, anchor.Y - height * 0.5f),
                (anchor.X - LabelGap - width, anchor.Y - LabelGap - height),
                (anchor.X + LabelGap, anchor.Y - LabelGap - height),
                (anchor.X - LabelGap - width, anchor.Y + LabelGap),
                (anchor.X + LabelGap, anchor.Y + LabelGap),
                (anchor.X - width * 0.5f, anchor.Y - LabelFarGap - height),
                (anchor.X - width * 0.5f, anchor.Y + LabelFarGap),
                (anchor.X - LabelFarGap - width, anchor.Y - height * 0.5f),
                (anchor.X + LabelFarGap, anchor.Y - height * 0.5f),
            };

            CurveLabelRect bestRect = default;
            float bestPenalty = float.PositiveInfinity;

            for (int i = 0; i < candidates.Length; i++)
            {
                float left = Math.Clamp(candidates[i].X, minLeft, maxLeft);
                float top = Math.Clamp(candidates[i].Y, minTop, maxTop);
                var rect = new CurveLabelRect(left, top, width, height);
                float penalty = ComputeLabelPenalty(rect, obstacles, avoidRect);
                if (penalty <= 0f)
                {
                    return rect;
                }

                if (penalty < bestPenalty)
                {
                    bestPenalty = penalty;
                    bestRect = rect;
                }
            }

            return bestRect;
        }

        private static float ComputeLabelPenalty(
            CurveLabelRect rect,
            ReadOnlySpan<CurveObstacle> obstacles,
            CurveLabelRect? avoidRect)
        {
            float penalty = 0f;

            for (int i = 0; i < obstacles.Length; i++)
            {
                CurveObstacle obs = obstacles[i];
                if (obs.Radius <= 0f)
                {
                    continue;
                }

                if (obs.X >= rect.Left && obs.X <= rect.Right && obs.Y >= rect.Top && obs.Y <= rect.Bottom)
                {
                    float escape = MathF.Min(
                        MathF.Min(obs.X - rect.Left, rect.Right - obs.X),
                        MathF.Min(obs.Y - rect.Top, rect.Bottom - obs.Y));
                    penalty += obs.Radius + escape;
                }
                else
                {
                    float nx = Math.Clamp(obs.X, rect.Left, rect.Right);
                    float ny = Math.Clamp(obs.Y, rect.Top, rect.Bottom);
                    float dx = obs.X - nx;
                    float dy = obs.Y - ny;
                    float distSq = dx * dx + dy * dy;
                    if (distSq < obs.Radius * obs.Radius)
                    {
                        penalty += obs.Radius - MathF.Sqrt(distSq);
                    }
                }
            }

            if (avoidRect is { } avoid)
            {
                float ox = MathF.Min(rect.Right, avoid.Right + LabelAvoidMargin) - MathF.Max(rect.Left, avoid.Left - LabelAvoidMargin);
                float oy = MathF.Min(rect.Bottom, avoid.Bottom + LabelAvoidMargin) - MathF.Max(rect.Top, avoid.Top - LabelAvoidMargin);
                if (ox > 0f && oy > 0f)
                {
                    penalty += ox + oy;
                }
            }

            return penalty;
        }
    }
}
