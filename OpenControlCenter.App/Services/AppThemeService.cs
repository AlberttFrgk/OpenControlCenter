using OpenControlCenter.App.Helpers;
using OpenControlCenter.App.Startup;
using OpenControlCenter.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace OpenControlCenter.App.Services;

/// <summary>Manages System, Dark Mica, Light Mica, pure AMOLED Black, and Glass Mica window theme &amp; backdrop state.</summary>
public sealed class AppThemeService : IDisposable
{
    private static readonly Color GlassTintColor = Color.FromArgb(0xFF, 0x1C, 0x1C, 0x22);

    // Surface and stroke tokens matching Glass Mica translucent glass panels over acrylic blur.
    private static readonly (string Key, Color Color)[] GlassBrushTokens =
    {
        ("CardBackgroundFillColorDefaultBrush", Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF)),
        ("CardBackgroundFillColorSecondaryBrush", Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF)),
        ("CardStrokeColorDefaultBrush", Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
        ("ExpanderHeaderBackground", Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF)),
        ("ExpanderContentBackground", Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF)),
        ("ExpanderHeaderBorderBrush", Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
        ("ExpanderContentBorderBrush", Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
        ("ControlFillColorDefaultBrush", Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF)),
        ("ControlFillColorSecondaryBrush", Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
        ("ControlFillColorTertiaryBrush", Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF)),
        ("ControlStrokeColorDefaultBrush", Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)),
        ("SubtleFillColorSecondaryBrush", Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)),
        ("SubtleFillColorTertiaryBrush", Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF)),
        ("LayerFillColorDefaultBrush", Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF)),
        ("LayerOnAcrylicFillColorDefaultBrush", Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF)),
        ("NavigationViewItemBackgroundSelected", Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
        ("NavigationViewItemBackgroundPointerOver", Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)),
        ("TextFillColorSecondaryBrush", Color.FromArgb(0x9E, 0xFF, 0xFF, 0xFF)),
    };

    private readonly LaunchOptions _options;
    private readonly GlassMica _glassController = new();
    private AppThemePreference _current;
    private bool _glassResourcesApplied;

    public void Dispose() => _glassController.Dispose();

    public event Action<AppThemePreference>? ThemeApplied;

    public AppThemeService(LaunchOptions options)
    {
        _options = options;
        _current = options.Simulate
            ? AppThemePreference.System
            : AppPreferencesStore.GetThemePreference();
    }

    public AppThemePreference Current => _current;

    public ElementTheme ElementTheme => _current switch
    {
        AppThemePreference.DarkMica => ElementTheme.Dark,
        AppThemePreference.LightMica => ElementTheme.Light,
        AppThemePreference.AmoledBlack => ElementTheme.Dark,
        AppThemePreference.GlassMica => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    public void SetTheme(AppThemePreference preference)
    {
        _current = preference;
        if (!_options.Simulate)
        {
            AppPreferencesStore.SetThemePreference(preference);
        }

        ThemeApplied?.Invoke(preference);
    }

    public void ApplyToWindow(Window window, Grid rootGrid)
    {
        var (elementTheme, titleBarTheme, useMica, isAmoled, isGlass) = _current switch
        {
            AppThemePreference.DarkMica => (ElementTheme.Dark, TitleBarTheme.Dark, true, false, false),
            AppThemePreference.LightMica => (ElementTheme.Light, TitleBarTheme.Light, true, false, false),
            AppThemePreference.AmoledBlack => (ElementTheme.Dark, TitleBarTheme.Dark, false, true, false),
            AppThemePreference.GlassMica => (ElementTheme.Dark, TitleBarTheme.Dark, false, false, true),
            _ => (ElementTheme.Default, TitleBarTheme.UseDefaultAppMode, true, false, false),
        };

        ApplyGlassBrushOverrides(rootGrid, isGlass, elementTheme);
        ApplyBackdrop(window, rootGrid, useMica, isAmoled, isGlass);
        window.AppWindow.TitleBar.PreferredTheme = titleBarTheme;
        ApplyTitleBarButtonColors(window, rootGrid);
    }

    private void ApplyBackdrop(Window window, Grid rootGrid, bool useMica, bool isAmoled, bool isGlass)
    {
        if (isGlass)
        {
            if (_glassController.Attach(window))
            {
                rootGrid.Background = null;
            }
            else
            {
                window.SystemBackdrop = null;
                rootGrid.Background = new SolidColorBrush(GlassTintColor);
            }
            return;
        }

        _glassController.Detach();

        if (useMica)
        {
            if (window.SystemBackdrop is not MicaBackdrop)
            {
                window.SystemBackdrop = new MicaBackdrop();
            }
            rootGrid.Background = null;
            return;
        }

        window.SystemBackdrop = null;
        rootGrid.Background = isAmoled ? new SolidColorBrush(Colors.Black) : null;
    }

    private void ApplyGlassBrushOverrides(Grid rootGrid, bool isGlass, ElementTheme targetTheme)
    {
        bool changed = _glassResourcesApplied != isGlass;
        if (isGlass)
        {
            foreach (var (key, color) in GlassBrushTokens)
            {
                rootGrid.Resources[key] = new SolidColorBrush(color);
            }
        }
        else if (_glassResourcesApplied)
        {
            foreach (var (key, _) in GlassBrushTokens)
            {
                rootGrid.Resources.Remove(key);
            }
        }
        _glassResourcesApplied = isGlass;

        // Flip RequestedTheme briefly when switching between dark variants so existing ThemeResource bindings re-resolve.
        if (changed && rootGrid.RequestedTheme == targetTheme)
        {
            rootGrid.RequestedTheme = targetTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        }
        rootGrid.RequestedTheme = targetTheme;
    }

    public void ApplyTitleBarButtonColors(Window window, FrameworkElement root)
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        bool isLight = _current switch
        {
            AppThemePreference.LightMica => true,
            AppThemePreference.DarkMica or AppThemePreference.AmoledBlack or AppThemePreference.GlassMica => false,
            _ => root.ActualTheme == ElementTheme.Light,
        };

        AppWindowTitleBar titleBar = window.AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        if (isLight)
        {
            titleBar.ButtonForegroundColor = Colors.Black;
            titleBar.ButtonHoverForegroundColor = Colors.Black;
            titleBar.ButtonPressedForegroundColor = Color.FromArgb(0xFF, 0x33, 0x33, 0x33);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0xFF, 0x66, 0x66, 0x66);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x14, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x20, 0x00, 0x00, 0x00);
        }
        else
        {
            titleBar.ButtonForegroundColor = Colors.White;
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonPressedForegroundColor = Color.FromArgb(0xFF, 0xD0, 0xD0, 0xD0);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0xFF, 0x88, 0x88, 0x88);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF);
        }
    }
}
