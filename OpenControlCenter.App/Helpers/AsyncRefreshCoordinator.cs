using OpenControlCenter.Utility;
using Microsoft.UI.Dispatching;

namespace OpenControlCenter.App.Helpers;

/// <summary>Coalesces background hardware refreshes with caller-defined flag merging so full-attach requests are never dropped.</summary>
internal sealed class AsyncRefreshCoordinator<TState, TSnapshot>
{
    private readonly DispatcherQueue _dispatcher;
    private readonly string _logScope;
    private readonly Func<bool> _isActive;
    private readonly Func<TState, TState, TState> _mergeState;
    private readonly Func<TState, TSnapshot> _fetch;
    private readonly Action<TState, TSnapshot> _apply;
    private readonly Func<bool>? _isSimulated;
    private bool _inFlight;
    private bool _pending;
    private TState _pendingState = default!;

    public AsyncRefreshCoordinator(
        DispatcherQueue dispatcher,
        string logScope,
        Func<bool> isActive,
        Func<TState, TState, TState> mergeState,
        Func<TState, TSnapshot> fetch,
        Action<TState, TSnapshot> apply,
        Func<bool>? isSimulated = null)
    {
        _dispatcher = dispatcher;
        _logScope = logScope;
        _isActive = isActive;
        _mergeState = mergeState;
        _fetch = fetch;
        _apply = apply;
        _isSimulated = isSimulated;
    }

    public void Request(TState state)
    {
        if (_isSimulated?.Invoke() == true)
        {
            TSnapshot snap = _fetch(state);
            _apply(state, snap);
            return;
        }

        if (_inFlight)
        {
            _pendingState = _pending ? _mergeState(_pendingState, state) : state;
            _pending = true;
            return;
        }

        _pending = false;
        _pendingState = default!;
        _inFlight = true;
        _ = Task.Run(() =>
        {
            try
            {
                TSnapshot snap = _fetch(state);
                _dispatcher.TryEnqueue(() =>
                {
                    if (_isActive())
                    {
                        _apply(state, snap);
                    }
                    Complete();
                });
            }
            catch (Exception ex)
            {
                AppLogger.Log(_logScope, ex);
                _dispatcher.TryEnqueue(Complete);
            }
        });
    }

    private void Complete()
    {
        _inFlight = false;
        if (_pending && _isActive())
        {
            TState nextState = _pendingState;
            _pending = false;
            _pendingState = default!;
            Request(nextState);
        }
        else
        {
            _pending = false;
            _pendingState = default!;
        }
    }
}
