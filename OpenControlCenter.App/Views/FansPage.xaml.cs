using System.ComponentModel;
using OpenControlCenter.App.Helpers;
using OpenControlCenter.App.Services;
using OpenControlCenter.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenControlCenter.App.Views;

public sealed partial class FansPage : Page
{
    private readonly UserSelectionSync _modeSync;

    public FansPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<FansViewModel>();
        Loc = App.Current.Services.GetRequiredService<LocService>();
        InitializeComponent();

        _modeSync = new UserSelectionSync(
            ModeSegmented,
            DispatcherQueue,
            () => ViewModel.IsModeInitialized && ModeSegmented.SelectedIndex >= 0,
            () => ViewModel.SelectFanMode(ModeSegmented.SelectedIndex),
            () =>
            {
                if (ModeSegmented.SelectedIndex != ViewModel.SelectedModeIndex)
                {
                    ModeSegmented.SelectedIndex = ViewModel.SelectedModeIndex;
                }
            });

        CpuCurveEditor.CurveCommitted += curve => ViewModel.CommitCpuCurve(curve);
        GpuCurveEditor.CurveCommitted += curve => ViewModel.CommitGpuCurve(curve);
    }

    public FansViewModel ViewModel { get; }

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
        if (e.PropertyName == nameof(FansViewModel.SelectedModeIndex))
        {
            _modeSync.Sync();
        }
    }
}
