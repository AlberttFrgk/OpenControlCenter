using System.Numerics;
using OpenControlCenter.Services;
using Windows.Foundation;

namespace OpenControlCenter.App.Helpers;

/// <summary>Keeps curve tooltip badges clamped inside the plot bounds and clear of markers across all locales.</summary>
internal static class CurveLabelPlacement
{
    public static (float Left, float Width) Fit(float anchor, float measuredWidth, float plotLeft, float plotWidth)
    {
        float width = Math.Min(Math.Max(0f, measuredWidth), Math.Max(0f, plotWidth));
        float left = Math.Clamp(anchor - width / 2f, plotLeft, plotLeft + Math.Max(0f, plotWidth - width));
        return (left, width);
    }

    public static CurveLabelRect Place(
        Vector2 anchor,
        float measuredWidth,
        float measuredHeight,
        Rect plot,
        ReadOnlySpan<CurveObstacle> obstacles,
        CurveLabelRect? avoidRect = null) =>
        FanCurveMath.PlaceLabel(
            new CurveLabelAnchor(anchor.X, anchor.Y, measuredWidth, measuredHeight),
            new CurveLabelRect((float)plot.X, (float)plot.Y, (float)plot.Width, (float)plot.Height),
            obstacles,
            avoidRect);
}
