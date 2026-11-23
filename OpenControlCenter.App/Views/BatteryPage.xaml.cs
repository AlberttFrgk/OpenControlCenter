using System.ComponentModel;
using OpenControlCenter.App.Helpers;
using OpenControlCenter.App.Services;
using OpenControlCenter.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenControlCenter.App.Views;

public sealed partial class BatteryPage : Page
{
    private readonly UserSelectionSync _modeSync;

    public BatteryPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<SystemViewModel>();
        Loc = App.Current.Services.GetRequiredService<LocService>();
        InitializeComponent();

        _modeSync = new UserSelectionSync(
            ChargeModeSegmented,
            DispatcherQueue,
            () => ViewModel.IsBatteryInitialized && ChargeModeSegmented.SelectedIndex >= 0,
            () => ViewModel.SelectBatteryMode(ChargeModeSegmented.SelectedIndex),
            () =>
            {
                if (ChargeModeSegmented.SelectedIndex != ViewModel.BatteryModeIndex)
                {
                    ChargeModeSegmented.SelectedIndex = ViewModel.BatteryModeIndex;
                }
            });
    }

    public SystemViewModel ViewModel { get; }

    public LocService Loc { get; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _modeSync.ResetInteraction();
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.Attach();
        _modeSync.Sync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _modeSync.ResetInteraction();
        ViewModel.Detach();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemViewModel.BatteryModeIndex))
        {
            _modeSync.Sync();
        }
    }
}
