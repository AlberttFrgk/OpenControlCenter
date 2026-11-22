using System.Globalization;
using OpenControlCenter.Services;
using Windows.UI;

namespace OpenControlCenter.App.Helpers;

/// <summary>Localized display formatting for temperatures, duties, and fan speeds.</summary>
public static class Units
{
    public static double ToDisplay(double celsius, bool fahrenheit) => fahrenheit ? celsius * 9.0 / 5.0 + 32.0 : celsius;

    public static string TemperatureWithUnit(double? celsius, bool fahrenheit)
    {
        if (celsius is not { } c)
        {
            return "--";
        }

        char unit = fahrenheit ? 'F' : 'C';
        return string.Create(CultureInfo.CurrentCulture, $"{Math.Round(ToDisplay(c, fahrenheit)):0}°{unit}");
    }

    public static string Percent(double? value) =>
        value is { } v ? string.Create(CultureInfo.CurrentCulture, $"{Math.Round(v):0}%") : "--";

    public static string RpmValue(int? rpm)
    {
        string unit = OpenControlCenter.Utility.LocalizationManager.T("FanRpmUnit");
        return rpm is { } r
            ? string.Create(CultureInfo.CurrentCulture, $"{r:0} {unit}")
            : $"-- {unit}";
    }

    public static string RpmNumber(int? rpm) =>
        rpm is { } r ? r.ToString("0", CultureInfo.InvariantCulture) : "--";
}

/// <summary>Maps temperatures onto the shared cool -> warm -> hot -> critical gradient.</summary>
public static class TemperatureScale
{
    private static readonly (double Celsius, Color Color)[] DarkStops =
    [
        (35, Color.FromArgb(255, 0x3D, 0xB8, 0xF5)),
        (55, Color.FromArgb(255, 0x3D, 0xD6, 0x8C)),
        (75, Color.FromArgb(255, 0xFF, 0xB2, 0x24)),
        (92, Color.FromArgb(255, 0xFF, 0x66, 0x66)),
    ];

    private static readonly (double Celsius, Color Color)[] LightStops =
    [
        (35, Color.FromArgb(255, 0x00, 0x6C, 0xBE)),
        (55, Color.FromArgb(255, 0x0D, 0x7A, 0x47)),
        (75, Color.FromArgb(255, 0xA6, 0x5B, 0x00)),
        (92, Color.FromArgb(255, 0xC9, 0x1D, 0x1D)),
    ];

    public static Color ColorFor(double celsius, bool isLight = false)
    {
        var stops = isLight ? LightStops : DarkStops;
        if (celsius <= stops[0].Celsius) return stops[0].Color;
        for (int i = 1; i < stops.Length; i++)
        {
            if (celsius <= stops[i].Celsius)
            {
                double t = (celsius - stops[i - 1].Celsius) / (stops[i].Celsius - stops[i - 1].Celsius);
                return Color.FromArgb(
                    255,
                    (byte)(stops[i - 1].Color.R + (stops[i].Color.R - stops[i - 1].Color.R) * t),
                    (byte)(stops[i - 1].Color.G + (stops[i].Color.G - stops[i - 1].Color.G) * t),
                    (byte)(stops[i - 1].Color.B + (stops[i].Color.B - stops[i - 1].Color.B) * t));
            }
        }
        return stops[^1].Color;
    }

    public static Color Lerp(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return Color.FromArgb(
            (byte)(a.A + (b.A - a.A) * t),
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
    }

    public static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    public static Color ToUiColor(ClevoRgbColor c, byte alpha = 255) => Color.FromArgb(alpha, c.R, c.G, c.B);
}

/// <summary>Fixed-capacity ring buffer of sensor samples (oldest first via indexer).</summary>
public sealed class HistoryBuffer(int capacity)
{
    private readonly double?[] _values = new double?[capacity];
    private int _next;
    private int _count;

    public int Capacity => capacity;

    public int Count => _count;

    public void Add(double? value)
    {
        _values[_next] = value;
        _next = (_next + 1) % capacity;
        _count = Math.Min(_count + 1, capacity);
    }

    public double? this[int index] => _values[(_next - _count + index + capacity) % capacity];
}
