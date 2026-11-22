using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace OpenControlCenter.App.Helpers;

/// <summary>Separates programmatic ViewModel selection sync from genuine pointer/keyboard user selection.</summary>
internal sealed class UserSelectionSync
{
    private readonly Selector _control;
    private readonly DispatcherQueue _dispatcher;
    private readonly Func<bool> _canCommit;
    private readonly Action _commitSelection;
    private readonly Action _applyVmSelection;
    private bool _syncing;
    private bool _userInteracted;

    public UserSelectionSync(
        Selector control,
        DispatcherQueue dispatcher,
        Func<bool> canCommit,
        Action commitSelection,
        Action applyVmSelection)
    {
        _control = control;
        _dispatcher = dispatcher;
        _canCommit = canCommit;
        _commitSelection = commitSelection;
        _applyVmSelection = applyVmSelection;

        _control.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _userInteracted = true), true);
        _control.PreviewKeyDown += (_, e) =>
        {
            if (IsActivationOrNavigationKey(e.Key))
            {
                _userInteracted = true;
            }
        };
        _control.Loaded += (_, _) => Sync();
        _control.SelectionChanged += (_, _) =>
        {
            if (_syncing || !_userInteracted || !_control.IsLoaded || !_canCommit())
            {
                return;
            }

            _userInteracted = false;
            _commitSelection();
        };
    }

    public void ResetInteraction() => _userInteracted = false;

    public void Sync()
    {
        _syncing = true;
        _userInteracted = false;
        try
        {
            _applyVmSelection();
        }
        finally
        {
            _dispatcher.TryEnqueue(() => _syncing = false);
        }
    }

    private static bool IsActivationOrNavigationKey(Windows.System.VirtualKey key) =>
        key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right or Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down
            or Windows.System.VirtualKey.Space or Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Home or Windows.System.VirtualKey.End;
}
