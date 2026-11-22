using System.Numerics;
using OpenControlCenter.App.Helpers;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace OpenControlCenter.App.Controls;

/// <summary>Win2D area chart with cool-to-critical temperature gradient fill.</summary>
public sealed partial class HistoryChart : CanvasElement
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(
        nameof(Series), typeof(HistoryBuffer), typeof(HistoryChart),
        new PropertyMetadata(null, (d, _) => ((HistoryChart)d).Invalidate()));

    public static readonly DependencyProperty SecondaryProperty = DependencyProperty.Register(
        nameof(Secondary), typeof(HistoryBuffer), typeof(HistoryChart),
        new PropertyMetadata(null, (d, _) => ((HistoryChart)d).Invalidate()));

    public static readonly DependencyProperty RevisionProperty = DependencyProperty.Register(
        nameof(Revision), typeof(int), typeof(HistoryChart),
        new PropertyMetadata(0, (d, _) => ((HistoryChart)d).Invalidate()));

    public HistoryBuffer? Series
    {
        get => (HistoryBuffer?)GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public HistoryBuffer? Secondary
    {
        get => (HistoryBuffer?)GetValue(SecondaryProperty);
        set => SetValue(SecondaryProperty, value);
    }

    public int Revision
    {
        get => (int)GetValue(RevisionProperty);
        set => SetValue(RevisionProperty, value);
    }

    public double Minimum { get; set; } = 25;

    public double Maximum { get; set; } = 100;

    protected override void OnDraw(CanvasDrawingSession session, Size size)
    {
        float w = (float)size.Width;
        float h = (float)size.Height;
        if (w < 4 || h < 4)
        {
            return;
        }

        for (int i = 1; i <= 3; i++)
        {
            float y = h * i / 4f;
            session.DrawLine(0, y, w, y, GridLine, 1);
        }

        if (Secondary is { Count: > 1 } secondary)
        {
            using CanvasGeometry? line = BuildPath(session, secondary, w, h, 0, 100, close: false);
            if (line is not null)
            {
                session.DrawGeometry(line, TextTertiary, 1.2f);
            }
        }

        if (Series is not { Count: > 1 } series)
        {
            return;
        }

        using (CanvasGeometry? area = BuildPath(session, series, w, h, Minimum, Maximum, close: true))
        {
            if (area is not null)
            {
                using CanvasLinearGradientBrush fill = Gradient(session, h, 0x55, fade: true);
                session.FillGeometry(area, fill);
            }
        }

        using (CanvasGeometry? line = BuildPath(session, series, w, h, Minimum, Maximum, close: false))
        {
            if (line is not null)
            {
                using var style = new CanvasStrokeStyle { LineJoin = CanvasLineJoin.Round };
                using CanvasLinearGradientBrush stroke = Gradient(session, h, 0xFF, fade: false);
                session.DrawGeometry(line, stroke, 2f, style);
            }
        }
    }

    private CanvasLinearGradientBrush Gradient(ICanvasResourceCreator creator, float h, byte alpha, bool fade)
    {
        const int Samples = 12;
        var stops = new CanvasGradientStop[Samples + 1];
        for (int i = 0; i <= Samples; i++)
        {
            float position = i / (float)Samples;
            Windows.UI.Color color = TemperatureScale.ColorFor(Maximum - position * (Maximum - Minimum), IsLight);
            stops[i] = new CanvasGradientStop
            {
                Position = position,
                Color = TemperatureScale.WithAlpha(color, (byte)(fade ? alpha * (1 - position) : alpha)),
            };
        }

        return new CanvasLinearGradientBrush(creator, stops)
        {
            StartPoint = new Vector2(0, 0),
            EndPoint = new Vector2(0, h)
        };
    }

    private static CanvasGeometry? BuildPath(ICanvasResourceCreator creator, HistoryBuffer buffer, float w, float h, double min, double max, bool close)
    {
        using var builder = new CanvasPathBuilder(creator);
        float step = w / Math.Max(1, buffer.Capacity - 1);
        float offset = (buffer.Capacity - buffer.Count) * step;
        bool open = false;
        float firstX = 0;
        float lastX = 0;
        bool any = false;

        for (int i = 0; i < buffer.Count; i++)
        {
            if (buffer[i] is not { } value)
            {
                if (open)
                {
                    CloseFigure(builder, close, firstX, lastX, h);
                    open = false;
                }
                continue;
            }

            float x = offset + i * step;
            float y = h - (float)Math.Clamp((value - min) / (max - min), 0, 1) * (h - 2) - 1;
            if (!open)
            {
                StartFigure(builder, close, x, y, h);
                firstX = x;
                open = true;
            }
            else
            {
                builder.AddLine(x, y);
            }

            lastX = x;
            any = true;
        }

        if (open)
        {
            CloseFigure(builder, close, firstX, lastX, h);
        }

        return any ? CanvasGeometry.CreatePath(builder) : null;
    }

    private static void StartFigure(CanvasPathBuilder builder, bool close, float x, float y, float h)
    {
        builder.BeginFigure(close ? new Vector2(x, h) : new Vector2(x, y));
        if (close)
        {
            builder.AddLine(x, y);
        }
    }

    private static void CloseFigure(CanvasPathBuilder builder, bool close, float firstX, float lastX, float h)
    {
        if (close)
        {
            builder.AddLine(lastX, h);
            builder.AddLine(firstX, h);
            builder.EndFigure(CanvasFigureLoop.Closed);
        }
        else
        {
            builder.EndFigure(CanvasFigureLoop.Open);
        }
    }
}
