using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Windows.UI;
using WinRT;

namespace OpenControlCenter.App.Helpers;

/// <summary>Applies the dark #1C1C22 translucent acrylic backdrop directly without SystemBackdrop subclass hooks.</summary>
internal sealed class GlassMica : IDisposable
{
    private static readonly Color SlateTint = Color.FromArgb(0xFF, 0x1C, 0x1C, 0x22);

    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _configuration;
    private Window? _window;

    public bool Attach(Window window)
    {
        if (!DesktopAcrylicController.IsSupported())
        {
            return false;
        }

        if (_controller is not null && ReferenceEquals(_window, window))
        {
            return true;
        }

        Detach();

        window.SystemBackdrop = null;
        _window = window;
        _window.Activated += OnWindowActivated;
        _window.Closed += OnWindowClosed;

        _configuration = new SystemBackdropConfiguration
        {
            IsInputActive = true,
            Theme = SystemBackdropTheme.Dark,
        };

        _controller = new DesktopAcrylicController
        {
            Kind = DesktopAcrylicKind.Thin,
            TintColor = SlateTint,
            FallbackColor = SlateTint,
            TintOpacity = 0.66f,
            LuminosityOpacity = 0.66f,
        };
        _controller.AddSystemBackdropTarget(window.As<ICompositionSupportsSystemBackdrop>());
        _controller.SetSystemBackdropConfiguration(_configuration);
        return true;
    }

    public void Detach()
    {
        if (_window is not null)
        {
            _window.Activated -= OnWindowActivated;
            _window.Closed -= OnWindowClosed;
            _window = null;
        }

        if (_controller is not null)
        {
            _controller.RemoveAllSystemBackdropTargets();
            _controller.Dispose();
            _controller = null;
        }

        _configuration = null;
    }

    public void Dispose() => Detach();

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_configuration is not null)
        {
            _configuration.IsInputActive = args.WindowActivationState != WindowActivationState.Deactivated;
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args) => Detach();
}
