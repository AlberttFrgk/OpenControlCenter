using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace OpenControlCenter.App.Controls;

/// <summary>Win2D drawing surface base that creates the CanvasControl while loaded and tears it down cleanly on unload.</summary>
public abstract partial class CanvasElement : UserControl
{
    private static readonly UISettings UiSettings = new();

    private readonly Grid _root = new();
    private CanvasControl? _canvas;

    protected CanvasElement()
    {
        Content = _root;
        FlowDirection = FlowDirection.LeftToRight;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => Invalidate();
    }

    protected Grid Root => _root;

    protected CanvasControl? Canvas => _canvas;

    public void Invalidate() => _canvas?.Invalidate();

    protected abstract void OnDraw(CanvasDrawingSession session, Size size);

    protected virtual void AttachInput(CanvasControl canvas)
    {
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_canvas is not null)
        {
            return;
        }

        UiSettings.ColorValuesChanged += OnColorValuesChanged;
        _canvas = new CanvasControl { ClearColor = Colors.Transparent };
        _canvas.Draw += (s, args) => OnDraw(args.DrawingSession, s.Size);
        AttachInput(_canvas);
        _root.Children.Insert(0, _canvas);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_canvas is null)
        {
            return;
        }

        UiSettings.ColorValuesChanged -= OnColorValuesChanged;
        _root.Children.Remove(_canvas);
        _canvas.RemoveFromVisualTree();
        _canvas = null;
    }

    private void OnColorValuesChanged(UISettings sender, object args) => DispatcherQueue.TryEnqueue(Invalidate);

    private static readonly AccessibilitySettings AccessSettings = new();

    protected static bool IsHighContrast => AccessSettings.HighContrast;
    protected bool IsLight => ActualTheme == ElementTheme.Light;
    protected static bool AnimationsEnabled => UiSettings.AnimationsEnabled;

    private Color ResolveThemeColor(UIColorType highContrastType, Color lightColor, Color darkColor)
    {
        if (IsHighContrast)
        {
            return UiSettings.GetColorValue(highContrastType);
        }

        return IsLight ? lightColor : darkColor;
    }

    protected Color TextPrimary => ResolveThemeColor(
        UIColorType.Foreground,
        Color.FromArgb(0xE4, 0, 0, 0),
        Colors.White);

    protected Color TextSecondary => ResolveThemeColor(
        UIColorType.Foreground,
        Color.FromArgb(0x9E, 0, 0, 0),
        Color.FromArgb(0xC5, 0xFF, 0xFF, 0xFF));

    protected Color TextTertiary => ResolveThemeColor(
        UIColorType.Foreground,
        Color.FromArgb(0xFF, 0x61, 0x61, 0x61),
        Color.FromArgb(0x87, 0xFF, 0xFF, 0xFF));

    protected Color Track => ResolveThemeColor(
        UIColorType.Foreground,
        Color.FromArgb(0x47, 0, 0, 0),
        Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF));

    protected Color GridLine
    {
        get
        {
            if (IsHighContrast)
            {
                return Color.FromArgb(0x40, 0x80, 0x80, 0x80);
            }

            return IsLight ? Color.FromArgb(0x1E, 0, 0, 0) : Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF);
        }
    }

    protected Color Accent => UiSettings.GetColorValue(IsLight ? UIColorType.AccentDark1 : UIColorType.AccentLight2);

    protected Color Surface => ResolveThemeColor(
        UIColorType.Background,
        Color.FromArgb(0xFF, 0xFB, 0xFB, 0xFB),
        Color.FromArgb(0xFF, 0x2B, 0x2B, 0x2B));
}
