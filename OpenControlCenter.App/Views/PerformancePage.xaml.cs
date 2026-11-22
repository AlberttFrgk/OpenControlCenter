using OpenControlCenter.App.Services;
using OpenControlCenter.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenControlCenter.App.Views;

public sealed partial class PerformancePage : Page
{
    public PerformancePage()
    {
        PowerView = App.Current.Services.GetRequiredService<DashboardViewModel>();
        SystemView = App.Current.Services.GetRequiredService<SystemViewModel>();
        Loc = App.Current.Services.GetRequiredService<LocService>();
        InitializeComponent();
    }

    public DashboardViewModel PowerView { get; }

    public SystemViewModel SystemView { get; }

    public LocService Loc { get; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        PowerView.ConfirmPowerSaverAsync = () => App.Current.ConfirmPowerSaverAsync(XamlRoot);
        PowerView.Attach();
        SystemView.Attach();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        PowerView.ConfirmPowerSaverAsync = null;
        PowerView.Detach();
        SystemView.Detach();
    }
}
