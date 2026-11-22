using System.Diagnostics;
using OpenControlCenter.App.Helpers;
using OpenControlCenter.Controls;
using OpenControlCenter.Services;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace OpenControlCenter.App.Controls;

/// <summary>Crisp vector Win2D keyboard preview supporting Clevo N-series, Slim Numpad, and 14" TKL models with live effects.</summary>
public sealed partial class KeyboardPreview : CanvasElement
{
    private readonly record struct KeyboardLayoutTransform(Rect Bounds, double OriginX, double OriginY, double Unit);

    private readonly Stopwatch _clock = new();
    private readonly List<CanvasGeometry> _keyShapes = new();
    private CanvasGeometry? _shapesGroup;
    private CanvasRenderTarget? _glowMask;
    private (Size Size, string LayoutKey, CanvasDevice? Device) _shapesFor;
    private string? _cachedLayoutKey;
    private List<Rect>? _cachedKeyRects;
    private Rect _cachedBounds;
    private int _lastEffectId = -1;
    private bool _ticking;
    private bool _loaded;

    public static readonly DependencyProperty SnapshotProperty = DependencyProperty.Register(
        nameof(Snapshot), typeof(KeyboardSnapshot), typeof(KeyboardPreview),
        new PropertyMetadata(null, (d, _) => ((KeyboardPreview)d).OnSnapshotChanged()));

    public static readonly DependencyProperty RevisionProperty = DependencyProperty.Register(
        nameof(Revision), typeof(int), typeof(KeyboardPreview),
        new PropertyMetadata(0, (d, _) => ((KeyboardPreview)d).OnSnapshotChanged()));

    public static readonly DependencyProperty LayoutKeyProperty = DependencyProperty.Register(
        nameof(LayoutKey), typeof(string), typeof(KeyboardPreview),
        new PropertyMetadata("clevo_15_nh", (d, _) => ((KeyboardPreview)d).OnLayoutKeyChanged()));

    public KeyboardPreview()
    {
        Loaded += (_, _) =>
        {
            _loaded = true;
            App.Current.WindowVisibilityChanged += UpdateTicking;
            UpdateTicking();
            Invalidate();
        };
        Unloaded += (_, _) =>
        {
            _loaded = false;
            App.Current.WindowVisibilityChanged -= UpdateTicking;
            UpdateTicking();
            DisposeShapes();
        };
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => UpdateTicking());
    }

    public KeyboardSnapshot? Snapshot
    {
        get => (KeyboardSnapshot?)GetValue(SnapshotProperty);
        set => SetValue(SnapshotProperty, value);
    }

    public int Revision
    {
        get => (int)GetValue(RevisionProperty);
        set => SetValue(RevisionProperty, value);
    }

    public string LayoutKey
    {
        get => (string)GetValue(LayoutKeyProperty);
        set => SetValue(LayoutKeyProperty, value);
    }

    private bool Shown => _loaded && Visibility == Visibility.Visible && App.Current.IsWindowVisible;

    private bool ShouldAnimate =>
        Shown && AnimationsEnabled && Snapshot is { LightOn: true, BrightnessStep: > 0, AnimationActive: true, ActiveEffect: not null };

    private void OnSnapshotChanged()
    {
        int newEffectId = Snapshot is { AnimationActive: true, ActiveEffect: { } eff } ? eff.Id : -1;
        if (newEffectId != _lastEffectId)
        {
            _lastEffectId = newEffectId;
            if (_ticking)
            {
                _clock.Restart();
            }
        }

        UpdateTicking();
        Invalidate();
    }

    private string ResolveEffectiveKey() =>
        !string.IsNullOrWhiteSpace(LayoutKey)
            ? LayoutKey
            : KeyboardLayoutCatalog.GetAssetKey(KeyboardLayoutId.Auto);

    private void UpdateTicking()
    {
        bool tick = ShouldAnimate;
        if (tick == _ticking)
        {
            return;
        }

        _ticking = tick;
        if (tick)
        {
            _clock.Restart();
            CompositionTarget.Rendering += OnRendering;
        }
        else
        {
            CompositionTarget.Rendering -= OnRendering;
            _clock.Stop();
        }
    }

    private void OnRendering(object? sender, object e)
    {
        if (!_ticking)
        {
            return;
        }
        Invalidate();
    }

    protected override void OnDraw(CanvasDrawingSession session, Size size)
    {
        if (size.Width < 40 || size.Height < 20)
        {
            return;
        }

        string effectiveKey = ResolveEffectiveKey();
        (List<Rect> keyRects, Rect bounds) = EnsureLayoutCached(effectiveKey);
        KeyboardLayoutTransform layout = ComputeLayoutTransform(size, bounds);
        DrawKeyboardTray(session, in layout, IsLight);

        CanvasGeometry shapes = GetOrBuildShapes(session, keyRects, (size, effectiveKey, session.Device), layout.OriginX, layout.OriginY, layout.Unit);
        Color offKeyFill = Color.FromArgb(0xFF, 0x23, 0x27, 0x31);
        Color offKeyStroke = Color.FromArgb(0xFF, 0x9C, 0xA3, 0xAF);
        session.FillGeometry(shapes, offKeyFill);
        session.DrawGeometry(shapes, offKeyStroke, 0.9f);

        if (Snapshot is not { LightOn: true, BrightnessStep: > 0 } snap)
        {
            return;
        }

        float baseGlow = IsLight ? 0.42f : 0.72f;
        byte baseAlpha = ComputeEffectiveAlpha(snap);

        if (!snap.AnimationActive || snap.ActiveEffect is not { } eff)
        {
            DrawStaticLighting(session, shapes, snap, baseAlpha, in layout, baseGlow);
            return;
        }

        if (snap.Capabilities.SupportsRgb && IsDirectionalWavePattern(eff.Pattern))
        {
            CanvasGradientStop[] waveStops = BuildWaveStops(snap, eff.Id, baseAlpha);
            bool vertical = eff.Pattern is KeyboardEffectPattern.IteWaveBottomTop or KeyboardEffectPattern.IteWaveTopBottom;
            using CanvasLinearGradientBrush waveBrush = CreateLinearBrush(session, waveStops, vertical, in layout);
            DrawBrushLitKeys(session, shapes, waveBrush, baseGlow, in layout);
            return;
        }

        SampleActiveEffectFrame(snap, eff, out EffectFrameSample sample);
        double level = sample.Brightness / 255.0;
        if (level <= 0.002)
        {
            // At 0% trough, leave only unlit chiclet keys visible with zero glow or fill bleed.
            return;
        }

        byte modAlpha = (byte)Math.Clamp(Math.Round(baseAlpha * level), 0, 255);
        float glowScale = (float)level;

        if (!snap.Capabilities.SupportsRgb)
        {
            Color white = Color.FromArgb(modAlpha, 245, 248, 255);
            DrawUniformOrFallback(session, shapes, white, baseGlow, glowScale, in layout);
            return;
        }

        if (eff.UsesUserColor && sample.UsesPwmBrightness && snap.Zones.PerZoneActive && !snap.Capabilities.SupportsIteDirectHid)
        {
            CanvasGradientStop[] zoneStops = BuildThreeZoneStops(snap.Zones.Left, snap.Zones.Center, snap.Zones.Right, modAlpha);
            using CanvasLinearGradientBrush zoneBrush = CreateHorizontalBrush(session, zoneStops, in layout);
            DrawBrushLitKeys(session, shapes, zoneBrush, baseGlow * glowScale, in layout);
            return;
        }

        if (sample.IsMultiZone)
        {
            CanvasGradientStop[] multiStops = BuildThreeZoneStops(sample.Left, sample.Center, sample.Right, modAlpha);
            using CanvasLinearGradientBrush multiBrush = CreateHorizontalBrush(session, multiStops, in layout);
            DrawBrushLitKeys(session, shapes, multiBrush, baseGlow * glowScale, in layout);
            return;
        }

        Color uniform = Color.FromArgb(modAlpha, sample.Left.R, sample.Left.G, sample.Left.B);
        DrawUniformOrFallback(session, shapes, uniform, baseGlow, glowScale, in layout);
    }

    private void OnLayoutKeyChanged() => Invalidate();

    private (List<Rect> KeyRects, Rect Bounds) EnsureLayoutCached(string effectiveKey)
    {
        if (!string.Equals(_cachedLayoutKey, effectiveKey, StringComparison.Ordinal) || _cachedKeyRects is null)
        {
            _cachedKeyRects = BuildLayout(effectiveKey);
            Rect computed = _cachedKeyRects[0];
            foreach (Rect r in _cachedKeyRects)
            {
                computed.Union(r);
            }
            _cachedBounds = computed;
            _cachedLayoutKey = effectiveKey;
        }

        return (_cachedKeyRects, _cachedBounds);
    }

    private static KeyboardLayoutTransform ComputeLayoutTransform(Size size, Rect bounds)
    {
        double unit = Math.Min((size.Width - 20.0) / bounds.Width, (size.Height - 16.0) / bounds.Height);
        double originX = (size.Width - bounds.Width * unit) * 0.5 - bounds.Left * unit;
        double originY = (size.Height - bounds.Height * unit) * 0.5 - bounds.Top * unit;
        return new KeyboardLayoutTransform(bounds, originX, originY, unit);
    }

    private static void DrawKeyboardTray(CanvasDrawingSession session, in KeyboardLayoutTransform layout, bool isLight)
    {
        float trayPad = (float)(layout.Unit * 0.24);
        var trayRect = new Rect(
            layout.OriginX + layout.Bounds.Left * layout.Unit - trayPad,
            layout.OriginY + layout.Bounds.Top * layout.Unit - trayPad,
            layout.Bounds.Width * layout.Unit + trayPad * 2.0,
            layout.Bounds.Height * layout.Unit + trayPad * 2.0);
        float trayRadius = (float)(layout.Unit * 0.14);
        Color trayFill = isLight ? Color.FromArgb(0xFF, 0x20, 0x24, 0x2C) : Color.FromArgb(0xFF, 0x13, 0x16, 0x1C);
        Color trayBorder = isLight ? Color.FromArgb(0x38, 0, 0, 0) : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF);
        session.FillRoundedRectangle(trayRect, trayRadius, trayRadius, trayFill);
        session.DrawRoundedRectangle(trayRect, trayRadius, trayRadius, trayBorder, 1f);
    }

    private void DrawUniformOrFallback(
        CanvasDrawingSession session,
        CanvasGeometry shapes,
        Color uniformColor,
        float baseGlow,
        float glowScale,
        in KeyboardLayoutTransform layout)
    {
        if (_glowMask is not null)
        {
            DrawUniformLitKeys(session, shapes, uniformColor, baseGlow, glowScale);
            return;
        }

        using CanvasLinearGradientBrush fallbackBrush = CreateHorizontalBrush(session, uniformColor, uniformColor, in layout);
        DrawBrushLitKeys(session, shapes, fallbackBrush, baseGlow * glowScale, in layout);
    }

    private void DrawUniformLitKeys(CanvasDrawingSession session, CanvasGeometry shapes, Color uniformColor, float baseGlow, float glowScale)
    {
        // Pre-baked glow mask + TintEffect eliminates per-frame 105-key GaussianBlur passes.
        byte glowAlpha = (byte)Math.Clamp(Math.Round(uniformColor.A * baseGlow * glowScale), 0, 255);
        if (glowAlpha > 0)
        {
            using var tintedGlow = new TintEffect
            {
                Source = _glowMask,
                Color = Color.FromArgb(glowAlpha, uniformColor.R, uniformColor.G, uniformColor.B)
            };
            session.DrawImage(tintedGlow);
        }
        session.FillGeometry(shapes, uniformColor);
    }

    private void DrawStaticLighting(
        CanvasDrawingSession session,
        CanvasGeometry shapes,
        KeyboardSnapshot snap,
        byte alpha,
        in KeyboardLayoutTransform layout,
        float baseGlow)
    {
        if (!snap.Capabilities.SupportsRgb)
        {
            Color white = Color.FromArgb(alpha, 245, 248, 255);
            DrawUniformOrFallback(session, shapes, white, baseGlow, 1.0f, in layout);
            return;
        }

        if (snap.Capabilities.SupportsMultiZone && snap.Zones.PerZoneActive)
        {
            CanvasGradientStop[] stops = BuildThreeZoneStops(snap.Zones.Left, snap.Zones.Center, snap.Zones.Right, alpha);
            using CanvasLinearGradientBrush zoneBrush = CreateHorizontalBrush(session, stops, in layout);
            DrawBrushLitKeys(session, shapes, zoneBrush, baseGlow, in layout);
            return;
        }

        Color solid = TemperatureScale.ToUiColor(snap.StaticColor, alpha);
        DrawUniformOrFallback(session, shapes, solid, baseGlow, 1.0f, in layout);
    }

    private static void DrawBrushLitKeys(
        CanvasDrawingSession session,
        CanvasGeometry shapes,
        CanvasLinearGradientBrush brush,
        float opacity,
        in KeyboardLayoutTransform layout)
    {
        using var lit = new CanvasCommandList(session);
        using (CanvasDrawingSession ds = lit.CreateDrawingSession())
        {
            ds.FillGeometry(shapes, brush);
        }

        using var glow = new GaussianBlurEffect
        {
            Source = lit,
            BlurAmount = (float)Math.Clamp(layout.Unit * 0.32, 2.0, 7.5),
            BorderMode = EffectBorderMode.Soft
        };
        using var faded = new OpacityEffect
        {
            Source = glow,
            Opacity = opacity
        };

        session.DrawImage(faded);
        session.DrawImage(lit);
    }

    private void SampleActiveEffectFrame(KeyboardSnapshot snap, KeyboardEffect effect, out EffectFrameSample sample)
    {
        int durationMs = GetAnimationDurationMs(snap.AnimationSpeed);
        double clockMs = _clock.IsRunning ? _clock.Elapsed.TotalMilliseconds : 0.0;
        double elapsedMs = effect.IsSoftware && KeyboardEffect.IsAnySoftwareEffectRunning()
            ? KeyboardEffects.GetCurrentLiveElapsedMs(durationMs)
            : clockMs;

        KeyboardEffectPreviewSampler.TrySampleFrame(
            new EffectSampleRequest(effect.Id, durationMs, elapsedMs, snap.StaticColor, 255),
            out sample);
    }

    private static int GetAnimationDurationMs(int speed) => speed switch
    {
        1 => 5000,
        3 => 1000,
        _ => 2500
    };

    private static bool IsDirectionalWavePattern(KeyboardEffectPattern pattern) =>
        pattern is KeyboardEffectPattern.HardwareWave
            or KeyboardEffectPattern.IteWaveLeftRight
            or KeyboardEffectPattern.IteWaveRightLeft
            or KeyboardEffectPattern.IteWaveBottomTop
            or KeyboardEffectPattern.IteWaveTopBottom
            or KeyboardEffectPattern.IteRainbow;

    private static byte ComputeEffectiveAlpha(KeyboardSnapshot snap)
    {
        int maxSteps = Math.Max(1, snap.Capabilities.MaxBrightnessLevels);
        double brightness = Math.Clamp((double)snap.BrightnessStep / maxSteps, 0.0, 1.0);
        return (byte)(255 * (0.35 + 0.65 * brightness));
    }

    private CanvasGeometry GetOrBuildShapes(
        CanvasDrawingSession session,
        List<Rect> keyRects,
        (Size, string, CanvasDevice?) cacheKey,
        double originX,
        double originY,
        double unit)
    {
        if (_shapesGroup is not null && _shapesFor == cacheKey)
        {
            return _shapesGroup;
        }

        DisposeShapes();
        double inset = unit * 0.068;
        float radius = (float)(unit * 0.08);

        foreach (Rect r in keyRects)
        {
            _keyShapes.Add(CanvasGeometry.CreateRoundedRectangle(
                session,
                (float)(originX + r.X * unit + inset),
                (float)(originY + r.Y * unit + inset),
                (float)Math.Max(1.0, r.Width * unit - inset * 2.0),
                (float)Math.Max(1.0, r.Height * unit - inset * 2.0),
                radius,
                radius));
        }

        _shapesGroup = CanvasGeometry.CreateGroup(session, _keyShapes.ToArray());

        // Pre-render the blurred glow silhouette once per layout/size so animation frames need no live blur pass.
        if (cacheKey.Item3 is { } device && cacheKey.Item1.Width > 0 && cacheKey.Item1.Height > 0)
        {
            var rawKeys = new CanvasCommandList(session);
            using (CanvasDrawingSession ds = rawKeys.CreateDrawingSession())
            {
                ds.FillGeometry(_shapesGroup, Colors.White);
            }
            using (rawKeys)
            using (var blur = new GaussianBlurEffect
            {
                Source = rawKeys,
                BlurAmount = (float)Math.Clamp(unit * 0.32, 2.0, 7.5),
                BorderMode = EffectBorderMode.Soft
            })
            {
                float dpi = session.Dpi;
                _glowMask = new CanvasRenderTarget(device, (float)cacheKey.Item1.Width, (float)cacheKey.Item1.Height, dpi);
                using CanvasDrawingSession maskDs = _glowMask.CreateDrawingSession();
                maskDs.Clear(Colors.Transparent);
                maskDs.DrawImage(blur);
            }
        }

        _shapesFor = cacheKey;
        return _shapesGroup;
    }

    private static CanvasGradientStop[] BuildThreeZoneStops(
        ClevoRgbColor left,
        ClevoRgbColor center,
        ClevoRgbColor right,
        byte alpha)
    {
        Color cLeft = TemperatureScale.ToUiColor(left, alpha);
        Color cCenter = TemperatureScale.ToUiColor(center, alpha);
        Color cRight = TemperatureScale.ToUiColor(right, alpha);

        return
        [
            new CanvasGradientStop { Position = 0.00f, Color = cLeft },
            new CanvasGradientStop { Position = 0.28f, Color = cLeft },
            new CanvasGradientStop { Position = 0.36f, Color = cCenter },
            new CanvasGradientStop { Position = 0.64f, Color = cCenter },
            new CanvasGradientStop { Position = 0.72f, Color = cRight },
            new CanvasGradientStop { Position = 1.00f, Color = cRight }
        ];
    }

    private static CanvasLinearGradientBrush CreateHorizontalBrush(
        CanvasDrawingSession session,
        Color startColor,
        Color endColor,
        in KeyboardLayoutTransform layout) =>
        new(session, startColor, endColor)
        {
            StartPoint = new((float)(layout.OriginX + layout.Bounds.Left * layout.Unit), 0f),
            EndPoint = new((float)(layout.OriginX + layout.Bounds.Right * layout.Unit), 0f)
        };

    private static CanvasLinearGradientBrush CreateHorizontalBrush(
        CanvasDrawingSession session,
        CanvasGradientStop[] stops,
        in KeyboardLayoutTransform layout) =>
        new(session, stops)
        {
            StartPoint = new((float)(layout.OriginX + layout.Bounds.Left * layout.Unit), 0f),
            EndPoint = new((float)(layout.OriginX + layout.Bounds.Right * layout.Unit), 0f)
        };

    private static CanvasLinearGradientBrush CreateLinearBrush(
        CanvasDrawingSession session,
        CanvasGradientStop[] stops,
        bool vertical,
        in KeyboardLayoutTransform layout) =>
        vertical
            ? new CanvasLinearGradientBrush(session, stops)
            {
                StartPoint = new(0f, (float)(layout.OriginY + layout.Bounds.Top * layout.Unit)),
                EndPoint = new(0f, (float)(layout.OriginY + layout.Bounds.Bottom * layout.Unit))
            }
            : CreateHorizontalBrush(session, stops, in layout);

    private CanvasGradientStop[] BuildWaveStops(KeyboardSnapshot snap, int id, byte alpha)
    {
        double speedMult = snap.AnimationSpeed switch
        {
            1 => 0.45,
            3 => 1.65,
            _ => 1.0
        };
        int durationMs = GetAnimationDurationMs(snap.AnimationSpeed);
        double elapsed = _clock.IsRunning ? _clock.Elapsed.TotalSeconds * speedMult : 0.0;
        double dir = (id == KeyboardEffects.WaveRightLeft.Id || id == KeyboardEffects.WaveBottomTop.Id) ? 1.0 : -1.0;
        double shift = elapsed * 0.35 * dir;
        double cycleMs = durationMs * 6.0;
        var stops = new CanvasGradientStop[7];
        for (int i = 0; i <= 6; i++)
        {
            double pos = i / 6.0;
            double phase = (((pos + shift) % 1.0) + 1.0) % 1.0;
            KeyboardEffectPreviewSampler.TryComputeEffectColor(
                new EffectSampleRequest(KeyboardEffects.SoftwareCycle.Id, durationMs, phase * cycleMs, new ClevoRgbColor(255, 0, 0), 255),
                out EffectSampleResult sample);
            stops[i] = new CanvasGradientStop
            {
                Position = (float)pos,
                Color = Color.FromArgb(alpha, sample.Color.R, sample.Color.G, sample.Color.B)
            };
        }

        return stops;
    }

    private static List<Rect> BuildLayout(string layoutKey)
    {
        var rects = new List<Rect>(110);

        // Row 0: 16 top keys (Esc, F1..F12, PrtSc, Ins, Del) spanning 15.0u
        double fw = 15.0 / 16.0;
        for (int i = 0; i < 16; i++)
        {
            rects.Add(new Rect(i * fw, 0.0, fw, 0.72));
        }

        // Row 1: ` 1..0 - = Backspace
        AddRow(rects, 0.88, 1.0, [1.0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2.0]);
        // Row 2: Tab Q..P [ ] \
        AddRow(rects, 1.88, 1.0, [1.5, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1.5]);
        // Row 3: Caps A..' Enter
        AddRow(rects, 2.88, 1.0, [1.75, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2.25]);

        if (string.Equals(layoutKey, "clevo_15_nh", StringComparison.Ordinal))
        {
            // N-series / ODM 15.6" (NH50/NP50/A715): 1.75u RShift + flush Up, Space 5.0u + AltGr + Menu + 1.75u Ctrl, 1u Numpad 0
            AddRow(rects, 3.88, 1.0, [2.25, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1.75, 1.0]);
            AddRow(rects, 4.88, 1.06, [1.25, 1.0, 1.0, 1.0, 5.0, 1.0, 1.0, 1.75, 1.0, 1.0, 1.0]);
            AddNumpad(rects, startX: 15.25, colW: 0.92, bottomRowStartX: 16.0);
        }
        else
        {
            AddFlushBottomWithCompactArrows(rects);
            if (string.Equals(layoutKey, "clevo_15_nl", StringComparison.Ordinal))
            {
                AddNumpad(rects, startX: 15.32, colW: 0.88);
            }
        }

        return rects;
    }

    private static void AddFlushBottomWithCompactArrows(List<Rect> rects)
    {
        AddRow(rects, 3.88, 1.0, [2.25, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2.75]);
        AddRow(rects, 4.88, 1.06, [1.25, 1.0, 1.0, 1.0, 5.75, 1.0, 1.0, 1.0]);
        rects.Add(new Rect(13.0, 4.88, 1.0, 0.51));
        rects.Add(new Rect(13.0, 5.43, 1.0, 0.51));
        rects.Add(new Rect(14.0, 4.88, 1.0, 1.06));
    }

    private static void AddNumpad(List<Rect> rects, double startX, double colW, double? bottomRowStartX = null)
    {
        for (int c = 0; c < 4; c++)
        {
            rects.Add(new Rect(startX + c * colW, 0.0, colW, 0.72));
            rects.Add(new Rect(startX + c * colW, 0.88, colW, 1.0));
        }

        for (int c = 0; c < 3; c++)
        {
            rects.Add(new Rect(startX + c * colW, 1.88, colW, 1.0));
            rects.Add(new Rect(startX + c * colW, 2.88, colW, 1.0));
            rects.Add(new Rect(startX + c * colW, 3.88, colW, 1.0));
        }
        rects.Add(new Rect(startX + 3 * colW, 1.88, colW, 2.0));

        double enterX = startX + 3 * colW;
        rects.Add(new Rect(enterX, 3.88, colW, 2.06));

        if (bottomRowStartX is { } customStartX)
        {
            double pairW = (enterX - customStartX) * 0.5;
            rects.Add(new Rect(customStartX, 4.88, pairW, 1.06));
            rects.Add(new Rect(customStartX + pairW, 4.88, pairW, 1.06));
        }
        else
        {
            rects.Add(new Rect(startX, 4.88, colW * 2.0, 1.06));
            rects.Add(new Rect(startX + 2 * colW, 4.88, colW, 1.06));
        }
    }

    private static void AddRow(List<Rect> rects, double y, double h, double[] widths)
    {
        double x = 0.0;
        foreach (double w in widths)
        {
            rects.Add(new Rect(x, y, w, h));
            x += w;
        }
    }

    private void DisposeShapes()
    {
        _glowMask?.Dispose();
        _glowMask = null;
        _shapesGroup?.Dispose();
        _shapesGroup = null;
        foreach (CanvasGeometry g in _keyShapes)
        {
            g.Dispose();
        }
        _keyShapes.Clear();
    }
}
