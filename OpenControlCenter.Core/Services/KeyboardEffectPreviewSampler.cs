#nullable enable
using OpenControlCenter.Controls;

namespace OpenControlCenter.Services;

internal readonly record struct EffectSampleRequest(
    int EffectId,
    int DurationMs,
    double ElapsedMs,
    ClevoRgbColor BaseColor,
    byte MaxBrightness);

internal readonly record struct EffectSampleResult(
    ClevoRgbColor Color,
    byte Brightness);

/// <summary>Computes live RGB/brightness preview samples for WinUI keyboard preview rendering.</summary>
internal static class KeyboardEffectPreviewSampler
{
    public static bool TrySampleFrame(in EffectSampleRequest request, out EffectFrameSample frame)
    {
        KeyboardEffect? effect = KeyboardEffect.LookUpEffectById(request.EffectId);
        if (effect == null)
        {
            frame = new EffectFrameSample(
                request.BaseColor,
                request.BaseColor,
                request.BaseColor,
                request.MaxBrightness,
                IsMultiZone: false,
                UsesPwmBrightness: false,
                PaletteIndex: 0);
            return false;
        }

        return KeyboardEffectPatterns.TrySample(
            effect.Pattern,
            request.DurationMs,
            request.ElapsedMs,
            request.BaseColor,
            request.MaxBrightness,
            out frame);
    }

    public static bool TryComputeEffectColor(in EffectSampleRequest request, out EffectSampleResult result)
    {
        if (TrySampleFrame(in request, out EffectFrameSample frame))
        {
            result = new EffectSampleResult(frame.Left, frame.Brightness);
            return true;
        }

        result = new EffectSampleResult(request.BaseColor, request.MaxBrightness);
        return false;
    }
}
