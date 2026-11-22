#nullable enable
using System;

namespace OpenControlCenter.Services
{
    public readonly record struct ScaledWindowBounds(
        int Width,
        int Height,
        int MinWidth,
        int MinHeight);

    /// <summary>
    /// Computes comfortable initial and minimum physical window bounds across 100%..200% DPI scaling
    /// so high-DPI laptops (125%, 150%, 175%) do not blow up past a reasonable screen footprint.
    /// </summary>
    public static class WindowScalingMath
    {
        public const int BaseLogicalWidth = 1060;
        public const int BaseLogicalHeight = 700;

        public static ScaledWindowBounds ComputeInitialBounds(int workWidth, int workHeight, uint dpi)
        {
            double scale = dpi > 0 ? Math.Clamp(dpi / 96.0, 1.0, 3.0) : 1.0;

            // Above 100% DPI WinUI already scales UI glyphs/cards by `scale`;
            // grow the physical outer window sub-linearly so 125%+ remains compact and framed.
            double effectiveScale = scale <= 1.0
                ? 1.0
                : 1.0 + (scale - 1.0) * 0.5;

            int maxWidth = Math.Max(640, (int)Math.Floor(workWidth * 0.86));
            int maxHeight = Math.Max(480, (int)Math.Floor(workHeight * 0.86));

            int width = Math.Min((int)Math.Round(BaseLogicalWidth * effectiveScale), maxWidth);
            int height = Math.Min((int)Math.Round(BaseLogicalHeight * effectiveScale), maxHeight);

            double minScale = Math.Min(effectiveScale, 1.25);
            int minWidth = Math.Min(Math.Max(520, width - 80), (int)Math.Round(760 * minScale));
            int minHeight = Math.Min(Math.Max(420, height - 80), (int)Math.Round(520 * minScale));

            return new ScaledWindowBounds(width, height, minWidth, minHeight);
        }
    }
}
