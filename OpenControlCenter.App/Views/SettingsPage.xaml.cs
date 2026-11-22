using OpenControlCenter.App.Services;
using OpenControlCenter.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenControlCenter.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<SettingsViewModel>();
        Loc = App.Current.Services.GetRequiredService<LocService>();
        InitializeComponent();
    }

    public SettingsViewModel ViewModel { get; }

    public LocService Loc { get; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        CapabilitiesRepeater.ItemsSource = ViewModel.Capabilities;
        ViewModel.ConfirmActionAsync = (title, message) =>
            App.Current.ShowConfirmDialogAsync(title, message, "CommonYes", "CommonCancel", defaultPrimary: false, xamlRoot: XamlRoot);
        ViewModel.ConfirmRestartAsync = (title, message) =>
            App.Current.ShowConfirmDialogAsync(title, message, "CommonYes", "CommonNo", defaultPrimary: true, xamlRoot: XamlRoot);
        ViewModel.ShowAlertAsync = (title, message) =>
            App.Current.ShowAlertDialogAsync(title, message, "CommonClose", xamlRoot: XamlRoot);
        ViewModel.Attach();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.Detach();
        CapabilitiesRepeater.ItemsSource = null;
        Bindings?.StopTracking();
        ViewModel.ConfirmActionAsync = null;
        ViewModel.ConfirmRestartAsync = null;
        ViewModel.ShowAlertAsync = null;
    }

    public void ExpandAboutAndScroll()
    {
        AboutExpander.IsExpanded = true;
        PageScroller.UpdateLayout();
        PageScroller.ChangeView(null, PageScroller.ScrollableHeight, null, disableAnimation: true);
    }
}
