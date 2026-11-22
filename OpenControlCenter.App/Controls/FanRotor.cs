using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.Foundation;
using Windows.UI;

namespace OpenControlCenter.App.Controls;

/// <summary>Animated Win2D blower impeller with compositor-driven spin and duty/boost perimeter ring.</summary>
public sealed partial class FanRotor : CanvasElement
{
    private const double VisualScale = 0.030;
    private const double MinTurnsPerSecond = 0.25;
    private const double MaxTurnsPerSecond = 3.20;
    private const int FullSpeedRpm = 6400;
    private const float ImpellerScale = 0.8f;
    private const string SpinProperty = nameof(Visual.RotationAngleInDegrees);

    private readonly Impeller _impeller = new();
    private readonly Visual _visual;
    private bool _animate = true;
    private double _currentSpeed;

    public static readonly DependencyProperty RpmProperty = DependencyProperty.Register(
        nameof(Rpm), typeof(int), typeof(FanRotor),
        new PropertyMetadata(0, (d, _) => ((FanRotor)d).OnRpmChanged()));

    public static readonly DependencyProperty BoostProperty = DependencyProperty.Register(
        nameof(Boost), typeof(double), typeof(FanRotor),
        new PropertyMetadata(double.NaN, (d, _) => ((FanRotor)d).Invalidate()));

    public FanRotor()
    {
        _impeller.HorizontalAlignment = HorizontalAlignment.Center;
        _impeller.VerticalAlignment = VerticalAlignment.Center;
        Root.Children.Add(_impeller);

        _visual = ElementCompositionPreview.GetElementVisual(_impeller);
        _impeller.SizeChanged += (_, e) =>
            _visual.CenterPoint = new Vector3((float)e.NewSize.Width / 2f, (float)e.NewSize.Height / 2f, 0f);
        SizeChanged += (_, e) =>
        {
            double side = Math.Min(e.NewSize.Width, e.NewSize.Height) * ImpellerScale;
            _impeller.Width = side;
            _impeller.Height = side;
        };

        Loaded += (_, _) =>
        {
            App.Current.WindowVisibilityChanged += UpdateAnimation;
            UpdateAnimation();
        };
        Unloaded += (_, _) =>
        {
            App.Current.WindowVisibilityChanged -= UpdateAnimation;
            _visual.StopAnimation(SpinProperty);
            _currentSpeed = 0;
        };
    }

    public int Rpm
    {
        get => (int)GetValue(RpmProperty);
        set => SetValue(RpmProperty, value);
    }

    public double Boost
    {
        get => (double)GetValue(BoostProperty);
        set => SetValue(BoostProperty, value);
    }

    private static double TurnsPerSecond(int rpm) =>
        rpm <= 0 ? 0 : Math.Clamp(rpm / 60.0 * VisualScale, MinTurnsPerSecond, MaxTurnsPerSecond);

    private void UpdateAnimation()
    {
        _animate = App.Current.IsWindowVisible && AnimationsEnabled;
        ApplySpin(TurnsPerSecond(Rpm), force: true);
        if (!_animate)
        {
            Invalidate();
        }
    }

    private void OnRpmChanged()
    {
        double speed = TurnsPerSecond(Rpm);
        _impeller.SetSpeed(speed, Math.Clamp(Rpm / (double)FullSpeedRpm, 0, 1));
        if (IsLoaded)
        {
            ApplySpin(speed);
        }
    }

    private void ApplySpin(double target, bool force = false)
    {
        if (!_animate)
        {
            if (force)
            {
                _visual.StopAnimation(SpinProperty);
            }
            _currentSpeed = target;
            return;
        }

        if (!force && Math.Abs(target - _currentSpeed) < 0.005)
        {
            return;
        }

        double previous = _currentSpeed;
        _currentSpeed = target;

        if (target <= 0)
        {
            if (previous <= 0 || force)
            {
                _visual.StopAnimation(SpinProperty);
            }
            else
            {
                FreezeAngle();
            }
            return;
        }

        Cruise(target);
    }

    private void FreezeAngle()
    {
        Compositor compositor = _visual.Compositor;
        ScalarKeyFrameAnimation hold = compositor.CreateScalarKeyFrameAnimation();
        hold.InsertExpressionKeyFrame(0, "Mod(this.StartingValue, 360)");
        hold.InsertExpressionKeyFrame(1, "Mod(this.StartingValue, 360)");
        hold.Duration = TimeSpan.FromMilliseconds(1);
        _visual.StartAnimation(SpinProperty, hold);
    }

    private void Cruise(double speed)
    {
        Compositor compositor = _visual.Compositor;
        ScalarKeyFrameAnimation loop = compositor.CreateScalarKeyFrameAnimation();
        loop.InsertExpressionKeyFrame(0, "Mod(this.StartingValue, 360)");
        loop.InsertExpressionKeyFrame(1, "Mod(this.StartingValue, 360) + 360", compositor.CreateLinearEasingFunction());
        loop.Duration = TimeSpan.FromSeconds(1.0 / speed);
        loop.IterationBehavior = AnimationIterationBehavior.Forever;
        _visual.StartAnimation(SpinProperty, loop);
    }

    protected override void OnDraw(CanvasDrawingSession session, Size size)
    {
        float diameter = (float)Math.Min(size.Width, size.Height);
        if (diameter < 8f)
        {
            return;
        }

        float stroke = Math.Max(3f, diameter * 0.028f);
        float radius = diameter / 2f - stroke;
        var center = new Vector2((float)size.Width / 2f, (float)size.Height / 2f);

        session.DrawCircle(center, radius, Track, stroke);
        session.DrawCircle(center, radius - stroke * 2.5f, GridLine, 1);

        double boost = Boost;
        if (double.IsNaN(boost) || boost <= 0)
        {
            return;
        }

        float fraction = (float)Math.Clamp(boost / 100.0, 0.0, 1.0);
        if (fraction >= 0.999f)
        {
            session.DrawCircle(center, radius, Accent, stroke);
            return;
        }

        using var builder = new CanvasPathBuilder(session);
        builder.BeginFigure(center + new Vector2(0, -radius));
        builder.AddArc(center, radius, radius, -MathF.PI / 2f, MathF.Tau * fraction);
        builder.EndFigure(CanvasFigureLoop.Open);
        using CanvasGeometry arc = CanvasGeometry.CreatePath(builder);
        using var round = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round };
        session.DrawGeometry(arc, Accent, stroke, round);
    }

    private static Color WithOpacity(Color c, float opacity) => Color.FromArgb((byte)(c.A * opacity), c.R, c.G, c.B);

    private static Vector2 Polar(float radius, float angle) => new(radius * MathF.Cos(angle), radius * MathF.Sin(angle));

    private sealed partial class Impeller : CanvasElement
    {
        private const int Blades = 9;
        private const float Sweep = 0.6f;
        private const float Thickness = 0.13f;

        private float _smear;
        private float _level;

        public void SetSpeed(double turnsPerSecond, double level)
        {
            const float maxSmear = MathF.Tau / Blades * 0.45f;
            float smear = maxSmear * (float)Math.Clamp(turnsPerSecond / MaxTurnsPerSecond, 0.0, 1.0);
            if (Math.Abs(smear - _smear) < 0.005f && Math.Abs(level - _level) < 0.01)
            {
                return;
            }
            _smear = smear;
            _level = (float)level;
            Invalidate();
        }

        protected override void OnDraw(CanvasDrawingSession session, Size size)
        {
            float radius = (float)Math.Min(size.Width, size.Height) / 2f;
            if (radius < 4f)
            {
                return;
            }

            var center = new Vector2((float)size.Width / 2f, (float)size.Height / 2f);
            float hub = radius * 0.36f;

            if (_level > 0)
            {
                session.FillCircle(center, radius, WithOpacity(TextPrimary, Math.Min(0.07f, _level * 0.08f)));
            }

            int copies = _smear > 0.03f ? Math.Min(4, (int)MathF.Ceiling(_smear / 0.05f) + 1) : 1;
            for (int k = 0; k < copies; k++)
            {
                float offset = copies == 1 ? 0f : -_smear * k / (copies - 1);
                using CanvasGeometry blades = BladeGeometry(session, center, hub * 0.96f, radius, offset);
                session.FillGeometry(blades, WithOpacity(TextSecondary, k == 0 ? 0.85f : 0.5f / copies));
            }

            session.FillCircle(center, hub, Surface);
            session.DrawCircle(center, hub, TextTertiary, 1);
            session.FillCircle(center, hub * 0.52f, Accent);
        }

        private static CanvasGeometry BladeGeometry(ICanvasResourceCreator creator, Vector2 center, float inner, float outer, float offset)
        {
            using var builder = new CanvasPathBuilder(creator);
            for (int i = 0; i < Blades; i++)
            {
                float a = offset + i * MathF.Tau / Blades;
                builder.BeginFigure(center + Polar(inner, a));
                builder.AddQuadraticBezier(
                    center + Polar((inner + outer) * 0.52f, a + Sweep * 0.22f),
                    center + Polar(outer, a + Sweep));
                builder.AddLine(center + Polar(outer, a + Sweep + Thickness));
                builder.AddQuadraticBezier(
                    center + Polar((inner + outer) * 0.5f, a + Sweep * 0.22f + Thickness * 1.4f),
                    center + Polar(inner, a + Thickness));
                builder.EndFigure(CanvasFigureLoop.Closed);
            }
            return CanvasGeometry.CreatePath(builder);
        }
    }
}
