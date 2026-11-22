using OpenControlCenter.App.Services;
using OpenControlCenter.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenControlCenter.App.Views;

public sealed partial class SystemPage : Page
{
    public SystemPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<SystemViewModel>();
        Loc = App.Current.Services.GetRequiredService<LocService>();
        InitializeComponent();

        ViewModel.ConfirmGpuMuxRestartAsync = async discrete =>
        {
            ContentDialogResult? result = await App.Current.ShowThreeWayDialogAsync(
                Loc["ToolsGpuMuxTitle"],
                Loc[discrete ? "ToolsGpuMuxSwitchedDgpu" : "ToolsGpuMuxSwitchedHybrid"],
                primaryTextKey: "SettingsDriverRestart",
                secondaryTextKey: "CommonConfirm",
                closeTextKey: "CommonCancel",
                defaultButton: ContentDialogButton.Secondary,
                xamlRoot: XamlRoot);
            return result switch
            {
                ContentDialogResult.Primary => true,
                ContentDialogResult.Secondary => false,
                _ => null,
            };
        };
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
