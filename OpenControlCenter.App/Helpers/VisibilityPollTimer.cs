using Microsoft.UI.Dispatching;

namespace OpenControlCenter.App.Helpers;

/// <summary>Runs a dispatcher polling timer only while attached and while the main window is visible.</summary>
internal sealed class VisibilityPollTimer : IDisposable
{
    private readonly DispatcherQueueTimer _timer;
    private bool _attached;
    private bool _disposed;

    public VisibilityPollTimer(DispatcherQueue dispatcher, TimeSpan interval, Action onTick, bool subscribeVisibility = true)
    {
        _timer = dispatcher.CreateTimer();
        _timer.Interval = interval;
        _timer.Tick += (_, _) => onTick();
        if (subscribeVisibility && App.Current is { } app)
        {
            app.WindowVisibilityChanged += UpdateState;
        }
    }

    public void Attach()
    {
        _attached = true;
        UpdateState();
    }

    public void Detach()
    {
        _attached = false;
        UpdateState();
    }

    public void UpdateState()
    {
        if (_disposed)
        {
            return;
        }

        bool visible = App.Current?.IsWindowVisible ?? true;
        if (_attached && visible)
        {
            if (!_timer.IsRunning)
            {
                _timer.Start();
            }
        }
        else if (_timer.IsRunning)
        {
            _timer.Stop();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _attached = false;
        _timer.Stop();
        if (App.Current is { } app)
        {
            app.WindowVisibilityChanged -= UpdateState;
        }
    }
}
