using System.Globalization;
using System.Numerics;
using OpenControlCenter.App.Helpers;
using OpenControlCenter.Services;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace OpenControlCenter.App.Controls;

/// <summary>Interactive 4-point (30°C-100°C) Clevo fan curve canvas with drag handles, keyboard nudge, and live thermal marker.</summary>
public sealed partial class FanCurveEditor : CanvasElement
{
    private const float PadLeft = 44f;
    private const float PadRight = 18f;
    private const float PadTop = 16f;
    private const float PadBottom = 30f;
    private const float HitRadius = 22f;
    private const float PointObstacleRadius = 13f;
    private const float LiveMarkerObstacleRadius = 12f;

    private readonly record struct TagBadgeSpec(
        Vector2 Anchor,
        string Text,
        Color Accent,
        CurveLabelRect? AvoidRect = null);

    private readonly int[] _temps = { 40, 60, 80, 95 };
    private readonly byte[] _duties = { 35, 50, 80, 100 };
    private readonly PointerEventHandler _pressedAnywhere;

    private int _dragging = -1;
    private int _hover = -1;
    private bool _dragMoved;
    private uint? _capturedPointerId;
    private UIElement? _windowRoot;

    public event Action<FanCurveData>? CurveCommitted;

    public static readonly DependencyProperty CurveProperty = DependencyProperty.Register(
        nameof(Curve), typeof(FanCurveData), typeof(FanCurveEditor),
        new PropertyMetadata(null, (d, e) => ((FanCurveEditor)d).OnCurveChanged((FanCurveData?)e.NewValue)));

    public static readonly DependencyProperty LiveTemperatureProperty = DependencyProperty.Register(
        nameof(LiveTemperature), typeof(double), typeof(FanCurveEditor),
        new PropertyMetadata(double.NaN, (d, _) => ((FanCurveEditor)d).Invalidate()));

    public static readonly DependencyProperty LivePercentProperty = DependencyProperty.Register(
        nameof(LivePercent), typeof(double), typeof(FanCurveEditor),
        new PropertyMetadata(double.NaN, (d, _) => ((FanCurveEditor)d).Invalidate()));

    public static readonly DependencyProperty UseFahrenheitProperty = DependencyProperty.Register(
        nameof(UseFahrenheit), typeof(bool), typeof(FanCurveEditor),
        new PropertyMetadata(false, (d, _) => ((FanCurveEditor)d).Invalidate()));

    public static readonly DependencyProperty SelectedIndexProperty = DependencyProperty.Register(
        nameof(SelectedIndex), typeof(int), typeof(FanCurveEditor),
        new PropertyMetadata(-1, (d, _) => ((FanCurveEditor)d).Invalidate()));

    public static readonly DependencyProperty CurveBrushProperty = DependencyProperty.Register(
        nameof(CurveBrush), typeof(SolidColorBrush), typeof(FanCurveEditor),
        new PropertyMetadata(null, (d, _) => ((FanCurveEditor)d).Invalidate()));

    public FanCurveEditor()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        KeyDown += OnKeyDown;
        _pressedAnywhere = OnPressedAnywhere;

        GotFocus += (_, _) =>
        {
            if (FocusState == FocusState.Keyboard && SelectedIndex < 0)
            {
                SelectedIndex = 0;
            }
            Invalidate();
        };
        LostFocus += (_, _) =>
        {
            Deselect();
            Invalidate();
        };
        IsEnabledChanged += (_, _) =>
        {
            if (!IsEnabled)
            {
                EndDrag(commit: false);
                _hover = -1;
                ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
                Invalidate();
            }
        };
        Loaded += (_, _) =>
        {
            _windowRoot = XamlRoot?.Content;
            _windowRoot?.AddHandler(PointerPressedEvent, _pressedAnywhere, handledEventsToo: true);
        };
        Unloaded += (_, _) =>
        {
            _windowRoot?.RemoveHandler(PointerPressedEvent, _pressedAnywhere);
            _windowRoot = null;
            _dragging = -1;
            _hover = -1;
            _dragMoved = false;
            _capturedPointerId = null;
            SelectedIndex = -1;
        };
    }

    public FanCurveData? Curve
    {
        get => (FanCurveData?)GetValue(CurveProperty);
        set => SetValue(CurveProperty, value);
    }

    public double LiveTemperature
    {
        get => (double)GetValue(LiveTemperatureProperty);
        set => SetValue(LiveTemperatureProperty, value);
    }

    public double LivePercent
    {
        get => (double)GetValue(LivePercentProperty);
        set => SetValue(LivePercentProperty, value);
    }

    public bool UseFahrenheit
    {
        get => (bool)GetValue(UseFahrenheitProperty);
        set => SetValue(UseFahrenheitProperty, value);
    }

    public int SelectedIndex
    {
        get => (int)GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    public SolidColorBrush? CurveBrush
    {
        get => (SolidColorBrush?)GetValue(CurveBrushProperty);
        set => SetValue(CurveBrushProperty, value);
    }

    private void OnCurveChanged(FanCurveData? curve)
    {
        if (_dragging < 0 && curve is not null)
        {
            FanCurveData clamped = FanCurveMath.ClampCurve(curve.Temps, curve.Duties);
            Array.Copy(clamped.Temps, _temps, FanCurveMath.PointCount);
            Array.Copy(clamped.Duties, _duties, FanCurveMath.PointCount);
        }
        Invalidate();
    }

    private static Rect Plot(Size size) => new(
        PadLeft,
        PadTop,
        Math.Max(1.0, size.Width - PadLeft - PadRight),
        Math.Max(1.0, size.Height - PadTop - PadBottom));

    private static float X(Rect plot, double celsius) =>
        (float)(plot.X + (celsius - FanCurveMath.MinTemp) / (FanCurveMath.MaxTemp - FanCurveMath.MinTemp) * plot.Width);

    private static float Y(Rect plot, double percent) =>
        (float)(plot.Y + plot.Height - percent / 100.0 * plot.Height);

    private static double TemperatureAt(Rect plot, double x) =>
        FanCurveMath.MinTemp + (x - plot.X) / plot.Width * (FanCurveMath.MaxTemp - FanCurveMath.MinTemp);

    private static double PercentAt(Rect plot, double y) =>
        (plot.Y + plot.Height - y) / plot.Height * 100.0;

    private Size CanvasSize => Canvas is { } c ? c.Size : new Size(ActualWidth, ActualHeight);

    protected override void OnDraw(CanvasDrawingSession session, Size size)
    {
        if (size.Width < 80 || size.Height < 80)
        {
            return;
        }

        Rect plot = Plot(size);
        using var labels = new CanvasTextFormat { FontSize = 11f, FontFamily = "Segoe UI Variable Text" };
        using var rightLabels = new CanvasTextFormat { FontSize = 11f, FontFamily = "Segoe UI Variable Text", HorizontalAlignment = CanvasHorizontalAlignment.Right };
        using var centered = new CanvasTextFormat { FontSize = 11f, FontFamily = "Segoe UI Variable Text", HorizontalAlignment = CanvasHorizontalAlignment.Center };

        DrawGridAndAxes(session, plot, rightLabels, centered);

        Color curveColor = CurveBrush?.Color ?? Accent;
        DrawCurveGeometry(session, plot, curveColor);

        Span<Vector2> pointCenters = stackalloc Vector2[FanCurveMath.PointCount];
        Span<CurveObstacle> obstacles = stackalloc CurveObstacle[FanCurveMath.PointCount + 1];
        for (int i = 0; i < FanCurveMath.PointCount; i++)
        {
            var center = new Vector2(X(plot, _temps[i]), Y(plot, _duties[i]));
            pointCenters[i] = center;
            obstacles[i] = new CurveObstacle(center.X, center.Y, PointObstacleRadius);
        }

        int obstacleCount = FanCurveMath.PointCount;
        bool hasLive = TryDrawLiveMarkerGuide(session, plot, out Vector2 liveCenter, out Color liveColor, out string liveText);
        if (hasLive)
        {
            obstacles[obstacleCount++] = new CurveObstacle(liveCenter.X, liveCenter.Y, LiveMarkerObstacleRadius);
        }

        bool keyboardFocused = FocusState == FocusState.Keyboard;
        DrawControlPoints(session, pointCenters, curveColor, keyboardFocused);

        ReadOnlySpan<CurveObstacle> activeObstacles = obstacles[..obstacleCount];
        CurveLabelRect? placedPointTag = null;
        int focusedTagIndex = keyboardFocused ? SelectedIndex : -1;
        int tagIndex = _dragging >= 0 ? _dragging : focusedTagIndex;
        if (tagIndex >= 0 && tagIndex < FanCurveMath.PointCount)
        {
            string pointText = $"{Units.TemperatureWithUnit(_temps[tagIndex], UseFahrenheit)} · {Units.Percent(_duties[tagIndex])}";
            placedPointTag = DrawTag(session, labels, plot, activeObstacles, new TagBadgeSpec(pointCenters[tagIndex], pointText, curveColor));
        }

        if (hasLive)
        {
            DrawTag(session, labels, plot, activeObstacles, new TagBadgeSpec(liveCenter, liveText, liveColor, placedPointTag));
        }
    }

    private void DrawGridAndAxes(
        CanvasDrawingSession session,
        Rect plot,
        CanvasTextFormat rightLabels,
        CanvasTextFormat centered)
    {
        for (int pct = 0; pct <= 100; pct += 20)
        {
            float y = Y(plot, pct);
            session.DrawLine((float)plot.X, y, (float)plot.Right, y, GridLine, 1f);
            session.DrawText(Units.Percent(pct), (float)plot.X - 8f, y - 8f, TextTertiary, rightLabels);
        }

        int labelEvery = plot.Width > 420 ? 10 : 20;
        for (int t = FanCurveMath.MinTemp; t <= FanCurveMath.MaxTemp; t += 10)
        {
            float x = X(plot, t);
            session.DrawLine(x, (float)plot.Y, x, (float)plot.Bottom, GridLine, 1f);
            if ((t - FanCurveMath.MinTemp) % labelEvery == 0)
            {
                string axisTemp = string.Create(CultureInfo.CurrentCulture, $"{Math.Round(Units.ToDisplay(t, UseFahrenheit)):0}°");
                session.DrawText(axisTemp, x, (float)plot.Bottom + 8f, TextTertiary, centered);
            }
        }
    }

    private void DrawCurveGeometry(CanvasDrawingSession session, Rect plot, Color curveColor)
    {
        using CanvasGeometry line = BuildLine(session, plot, close: false);
        using CanvasGeometry area = BuildLine(session, plot, close: true);
        using (var fill = new CanvasLinearGradientBrush(session, TemperatureScale.WithAlpha(curveColor, 0x50), TemperatureScale.WithAlpha(curveColor, 0x04))
        {
            StartPoint = new Vector2(0f, (float)plot.Y),
            EndPoint = new Vector2(0f, (float)plot.Bottom),
        })
        {
            session.FillGeometry(area, fill);
        }

        using var style = new CanvasStrokeStyle { LineJoin = CanvasLineJoin.Round };
        session.DrawGeometry(line, curveColor, 2.5f, style);
    }

    private void DrawControlPoints(
        CanvasDrawingSession session,
        ReadOnlySpan<Vector2> pointCenters,
        Color curveColor,
        bool keyboardFocused)
    {
        for (int i = 0; i < FanCurveMath.PointCount; i++)
        {
            bool isSelected = keyboardFocused && i == SelectedIndex;
            bool isActive = i == _dragging || isSelected;
            bool isHover = !isActive && _dragging < 0 && i == _hover;
            DrawSingleControlPoint(session, pointCenters[i], curveColor, isActive, isHover, isSelected);
        }
    }

    private void DrawSingleControlPoint(
        CanvasDrawingSession session,
        Vector2 center,
        Color curveColor,
        bool isActive,
        bool isHover,
        bool isSelected)
    {
        float idleRadius = isHover ? 7f : 6f;
        float radius = isActive ? 7.5f : idleRadius;
        session.FillCircle(center, radius, isActive ? curveColor : Surface);
        if (isHover)
        {
            session.FillCircle(center, radius, TemperatureScale.WithAlpha(curveColor, 0x40));
        }
        session.DrawCircle(center, radius, curveColor, 2.5f);
        if (isSelected)
        {
            session.DrawCircle(center, radius + 4f, TextPrimary, 1.5f);
        }
    }

    private CanvasGeometry BuildLine(ICanvasResourceCreator creator, Rect plot, bool close)
    {
        using var builder = new CanvasPathBuilder(creator);
        var start = new Vector2((float)plot.X, Y(plot, _duties[0]));
        builder.BeginFigure(close ? new Vector2((float)plot.X, (float)plot.Bottom) : start);
        if (close)
        {
            builder.AddLine(start);
        }

        for (int i = 0; i < FanCurveMath.PointCount; i++)
        {
            builder.AddLine(X(plot, _temps[i]), Y(plot, _duties[i]));
        }

        builder.AddLine((float)plot.Right, Y(plot, _duties[FanCurveMath.PointCount - 1]));
        if (close)
        {
            builder.AddLine((float)plot.Right, (float)plot.Bottom);
            builder.EndFigure(CanvasFigureLoop.Closed);
        }
        else
        {
            builder.EndFigure(CanvasFigureLoop.Open);
        }

        return CanvasGeometry.CreatePath(builder);
    }

    private bool TryDrawLiveMarkerGuide(
        CanvasDrawingSession session,
        Rect plot,
        out Vector2 markerCenter,
        out Color markerColor,
        out string markerText)
    {
        if (double.IsNaN(LiveTemperature))
        {
            markerCenter = default;
            markerColor = default;
            markerText = string.Empty;
            return false;
        }

        double temp = Math.Clamp(LiveTemperature, FanCurveMath.MinTemp, FanCurveMath.MaxTemp);
        double percent = double.IsNaN(LivePercent)
            ? FanCurveMath.EvaluateDuty(new FanCurveData(_temps, _duties), temp)
            : Math.Clamp(LivePercent, 0, 100);

        float x = X(plot, temp);
        float y = Y(plot, percent);
        markerCenter = new Vector2(x, y);
        markerColor = TemperatureScale.ColorFor(LiveTemperature, IsLight);
        markerText = $"{Units.TemperatureWithUnit(LiveTemperature, UseFahrenheit)} · {Units.Percent(percent)}";

        using var dashed = new CanvasStrokeStyle { DashStyle = CanvasDashStyle.Dash };
        session.DrawLine(x, (float)plot.Bottom, x, y, TemperatureScale.WithAlpha(markerColor, 0xC0), 1.5f, dashed);
        session.FillCircle(x, y, 9f, TemperatureScale.WithAlpha(markerColor, 0x40));
        session.FillCircle(x, y, 4.5f, markerColor);
        return true;
    }

    private CurveLabelRect? DrawTag(
        CanvasDrawingSession session,
        CanvasTextFormat format,
        Rect plot,
        ReadOnlySpan<CurveObstacle> obstacles,
        in TagBadgeSpec badge)
    {
        using var layout = new CanvasTextLayout(session, badge.Text, format, 400f, 40f);
        float measuredWidth = (float)layout.LayoutBounds.Width + 16f;
        float measuredHeight = (float)layout.LayoutBounds.Height + 8f;
        CurveLabelRect rect = CurveLabelPlacement.Place(badge.Anchor, measuredWidth, measuredHeight, plot, obstacles, badge.AvoidRect);
        if (rect.Width <= 0f || rect.Height <= 0f)
        {
            return null;
        }

        using CanvasActiveLayer clip = session.CreateLayer(1f, new Rect(rect.Left, rect.Top, rect.Width, rect.Height));
        session.FillRoundedRectangle(rect.Left, rect.Top, rect.Width, rect.Height, 4f, 4f, Surface);
        session.DrawRoundedRectangle(rect.Left, rect.Top, rect.Width, rect.Height, 4f, 4f, badge.Accent, 1f);
        session.DrawTextLayout(layout, rect.Left + 8f, rect.Top + 4f, TextPrimary);
        return rect;
    }

    protected override void AttachInput(CanvasControl canvas)
    {
        canvas.PointerPressed += OnPointerPressed;
        canvas.PointerMoved += OnPointerMoved;
        canvas.PointerReleased += OnPointerReleased;
        canvas.PointerCanceled += OnPointerCanceled;
        canvas.PointerCaptureLost += (_, _) => EndDrag(commit: _dragMoved);
        canvas.PointerExited += (_, _) =>
        {
            if (_dragging < 0 && _hover >= 0)
            {
                _hover = -1;
                Invalidate();
            }
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
        };
    }

    private int HitTest(Point position)
    {
        Rect plot = Plot(CanvasSize);
        int bestIndex = -1;
        double bestDistSq = HitRadius * HitRadius;
        for (int i = 0; i < FanCurveMath.PointCount; i++)
        {
            double dx = position.X - X(plot, _temps[i]);
            double dy = position.Y - Y(plot, _duties[i]);
            double distSq = dx * dx + dy * dy;
            if (distSq <= bestDistSq)
            {
                bestDistSq = distSq;
                bestIndex = i;
            }
        }
        return bestIndex;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!IsEnabled)
        {
            return;
        }

        PointerPoint pt = e.GetCurrentPoint(Canvas);
        if (pt.PointerDeviceType == PointerDeviceType.Mouse && !pt.Properties.IsLeftButtonPressed)
        {
            return;
        }

        int hit = HitTest(pt.Position);
        if (hit < 0)
        {
            Deselect();
            return;
        }

        if (_dragging >= 0)
        {
            EndDrag(commit: _dragMoved);
        }

        if (SelectedIndex >= 0)
        {
            SelectedIndex = -1;
        }

        _dragging = hit;
        _dragMoved = false;
        _capturedPointerId = e.Pointer.PointerId;
        Canvas?.CapturePointer(e.Pointer);
        e.Handled = true;
        Invalidate();
    }

    private void OnPressedAnywhere(object sender, PointerRoutedEventArgs e)
    {
        for (DependencyObject? el = e.OriginalSource as DependencyObject; el is not null; el = VisualTreeHelper.GetParent(el))
        {
            if (el == this)
            {
                return;
            }
        }
        Deselect();
    }

    private void Deselect()
    {
        if (SelectedIndex >= 0 && _dragging < 0)
        {
            SelectedIndex = -1;
        }
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint pt = e.GetCurrentPoint(Canvas);
        Point pos = pt.Position;
        if (_dragging < 0)
        {
            UpdateHoverAndCursor(pos, invalidateIfUnchanged: false);
            return;
        }

        if (_capturedPointerId.HasValue && e.Pointer.PointerId != _capturedPointerId.Value)
        {
            return;
        }

        if (TryReleaseDragIfMouseReleased(pt, pos, e.Pointer))
        {
            return;
        }

        Rect plot = Plot(CanvasSize);
        _dragMoved |= MovePoint(_dragging, TemperatureAt(plot, pos.X), PercentAt(plot, pos.Y), commit: false);
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging < 0 || (_capturedPointerId.HasValue && e.Pointer.PointerId != _capturedPointerId.Value))
        {
            return;
        }

        Point pos = e.GetCurrentPoint(Canvas).Position;
        CompleteDragAt(pos, e.Pointer);
        e.Handled = true;
    }

    private bool TryReleaseDragIfMouseReleased(PointerPoint pt, Point pos, Pointer pointer)
    {
        if (pt.PointerDeviceType != PointerDeviceType.Mouse || pt.Properties.IsLeftButtonPressed)
        {
            return false;
        }

        CompleteDragAt(pos, pointer);
        return true;
    }

    private void CompleteDragAt(Point pos, Pointer pointer)
    {
        bool shouldCommit = _dragMoved;
        Canvas?.ReleasePointerCapture(pointer);
        EndDrag(commit: shouldCommit);
        UpdateHoverAndCursor(pos, invalidateIfUnchanged: true);
    }

    private void UpdateHoverAndCursor(Point pos, bool invalidateIfUnchanged)
    {
        int hover = IsEnabled ? HitTest(pos) : -1;
        bool changed = hover != _hover;
        if (changed)
        {
            _hover = hover;
        }

        if (changed || invalidateIfUnchanged)
        {
            ProtectedCursor = InputSystemCursor.Create(hover >= 0 ? InputSystemCursorShape.SizeAll : InputSystemCursorShape.Arrow);
            Invalidate();
        }
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging >= 0)
        {
            bool shouldCommit = _dragMoved;
            Canvas?.ReleasePointerCapture(e.Pointer);
            EndDrag(commit: shouldCommit);
        }

        _hover = -1;
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
        Invalidate();
    }

    private void EndDrag(bool commit)
    {
        if (_dragging < 0)
        {
            return;
        }

        _dragging = -1;
        _dragMoved = false;
        _capturedPointerId = null;

        if (FocusState != FocusState.Keyboard && SelectedIndex >= 0)
        {
            SelectedIndex = -1;
        }

        if (commit)
        {
            Commit();
        }
        else
        {
            Invalidate();
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!IsEnabled)
        {
            return;
        }

        if (SelectedIndex < 0 || SelectedIndex >= FanCurveMath.PointCount)
        {
            if (e.Key is VirtualKey.Left or VirtualKey.Right)
            {
                SelectedIndex = e.Key == VirtualKey.Left ? FanCurveMath.PointCount - 1 : 0;
                e.Handled = true;
            }
            return;
        }

        int step = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) ? 5 : 1;

        int t = _temps[SelectedIndex];
        int d = _duties[SelectedIndex];
        switch (e.Key)
        {
            case VirtualKey.Left: MovePoint(SelectedIndex, t - step, d, commit: true); break;
            case VirtualKey.Right: MovePoint(SelectedIndex, t + step, d, commit: true); break;
            case VirtualKey.Up: MovePoint(SelectedIndex, t, d + step, commit: true); break;
            case VirtualKey.Down: MovePoint(SelectedIndex, t, d - step, commit: true); break;
            case VirtualKey.PageUp:
                SelectedIndex = (SelectedIndex + 1) % FanCurveMath.PointCount;
                break;
            case VirtualKey.PageDown:
                SelectedIndex = (SelectedIndex - 1 + FanCurveMath.PointCount) % FanCurveMath.PointCount;
                break;
            case VirtualKey.Home:
                SelectedIndex = 0;
                break;
            case VirtualKey.End:
                SelectedIndex = FanCurveMath.PointCount - 1;
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private bool MovePoint(int index, double temperature, double duty, bool commit)
    {
        int lowTemp = index > 0 ? _temps[index - 1] + 1 : FanCurveMath.MinTemp;
        int highTemp = index < FanCurveMath.PointCount - 1 ? _temps[index + 1] - 1 : FanCurveMath.MaxTemp;
        int lowDuty = index > 0 ? _duties[index - 1] : 0;
        int highDuty = index < FanCurveMath.PointCount - 1 ? _duties[index + 1] : 100;

        int newTemp = (int)Math.Round(Math.Clamp(temperature, lowTemp, highTemp));
        byte newDuty = (byte)Math.Round(Math.Clamp(duty, lowDuty, highDuty));
        bool changed = newTemp != _temps[index] || newDuty != _duties[index];

        _temps[index] = newTemp;
        _duties[index] = newDuty;

        if (commit)
        {
            Commit();
        }
        else if (changed)
        {
            Invalidate();
        }

        return changed;
    }

    private void Commit()
    {
        var updated = FanCurveMath.ClampCurve(_temps, _duties);
        Curve = updated;
        CurveCommitted?.Invoke(updated);
        Invalidate();
    }
}
