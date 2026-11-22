using OpenControlCenter.App.Services;
using OpenControlCenter.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenControlCenter.App.Views;

public sealed partial class BatteryPage : Page
{
    public BatteryPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<SystemViewModel>();
        Loc = App.Current.Services.GetRequiredService<LocService>();
        InitializeComponent();
    }

    public SystemViewModel ViewModel { get; }

    public LocService Loc { get; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.Attach();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.Detach();
    }
}
